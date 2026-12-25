using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

/// <param name="Stop">Set when the run cannot go on; the text is the reason for the user.</param>
public sealed record WorkspaceActionResult(
    string Observation,
    WorkspaceChangeInfo? Change = null,
    string? FilePath = null,
    bool NoOp = false,
    string? Stop = null);

/// <summary>Connects <see cref="WorkspaceAgentLoop"/> to the database, the settings and the loaded model.</summary>
public sealed class WorkspaceAgentService(
    RudraDbContext db,
    WorkspaceFileService files,
    WorkspacePromptBuilder prompts,
    LlamaClient llama,
    LlamaServerManager manager,
    WorkspaceRunRegistry registry,
    IOptions<WorkspaceOptions> options,
    ILogger<WorkspaceAgentService> logger)
{
    public async Task RunAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.WorkspaceRuns.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null || run.Status != WorkspaceRunStatus.Queued)
            return;

        await new WorkspaceAgentLoop(run, files, prompts, llama, registry, options.Value, logger, LoadedModelAsync, SaveAsync)
            .RunAsync(ct);
    }

    /// <summary>Waits while a model loads. Asked before every turn, because the user can switch or stop it during a run.</summary>
    private async Task<(string Slug, int ContextSize)> LoadedModelAsync(CancellationToken ct)
    {
        try
        {
            await manager.WaitUntilReadyAsync(ct);
        }
        catch (InvalidOperationException ex)
        {
            throw new WorkspaceException(409, ex.Message);
        }

        return manager.Status is { ModelSlug: { } slug, ContextSize: { } contextSize }
            ? (slug, contextSize)
            : throw new WorkspaceException(409, "No model is loaded. Open Models and load one first.");
    }

    private async Task SaveAsync(WorkspaceStep? step)
    {
        if (step is not null)
            db.WorkspaceSteps.Add(step);

        try
        {
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch when (step is not null)
        {
            // Otherwise the bad row is tried again with every later save, the final status included.
            db.Entry(step).State = EntityState.Detached;
            throw;
        }
    }
}

/// <summary>
/// Executes one workspace run: asks the model for tagged actions, validates and applies
/// them through <see cref="WorkspaceFiles"/>, and feeds observations back until DONE.
/// </summary>
internal sealed class WorkspaceAgentLoop(
    WorkspaceRun run,
    WorkspaceFiles files,
    WorkspacePromptBuilder prompts,
    LlamaClient llama,
    WorkspaceRunRegistry registry,
    WorkspaceOptions options,
    ILogger logger,
    Func<CancellationToken, Task<(string Slug, int ContextSize)>> loadedModel,
    Func<WorkspaceStep?, Task> save)
{
    private const int MaxBadReplies = 3;
    private const int MaxSameAction = 3;
    private const int MaxErrorsInARow = 6;
    private const int MaxCutReplies = 5;
    private const int MaxAttempts = 3;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>First part of a file that did not fit in one reply. It is written to disk only once it is whole.</summary>
    private sealed record Draft(string Path, WorkspaceActionKind Kind, string Content);

    private readonly Queue<string> _recent = new();
    private readonly HashSet<string> _completed = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _actions = [];
    private IReadOnlyList<WorkspacePlanItem>? _plan;
    private string _project = string.Empty;
    private string _systemPrompt = string.Empty;
    private int _contextSize = options.RequiredContextSize;
    private int _stepIndex;
    private int _cutReplies;
    private Draft? _draft;

    /// <summary>The file that is in the prompt in full. Every turn has a new prompt, so it is at most one.</summary>
    private (string Path, string Hash)? _shown;

    public async Task RunAsync(CancellationToken ct)
    {
        try
        {
            run.StartedAt = DateTimeOffset.UtcNow;
            _project = run.ProjectPath = files.NormalizeProject(run.ProjectPath);
            _systemPrompt = prompts.SystemPrompt(_project, run.Mode, run.Prompt);
            await SetStateAsync(run.Mode == WorkspaceRunMode.Build ? WorkspaceRunStatus.Planning : WorkspaceRunStatus.Running);

            if (run.Mode != WorkspaceRunMode.Build || await AgreePlanAsync(ct))
                await WorkAsync(ct);
        }
        catch (OperationCanceledException) when (registry.IsCancelled(run.Id))
        {
            logger.LogInformation("Workspace run {RunId} cancelled", run.Id);
            await FinishAsync(WorkspaceRunStatus.Cancelled, "Cancelled.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await FinishAsync(WorkspaceRunStatus.Failed, "The model took too long to answer.");
        }
        catch (WorkspaceException ex)
        {
            logger.LogWarning(ex, "Workspace run {RunId} failed", run.Id);
            await FinishAsync(WorkspaceRunStatus.Failed, ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Workspace run {RunId} failed unexpectedly", run.Id);
            await FinishAsync(WorkspaceRunStatus.Failed, "The run failed: " + files.Describe(ex).Message);
        }
        // Any other cancellation means that the API is stopping. The worker records that.
    }

    /* ---------------------------------------------------------------------- plan */

    /// <summary>Gets a plan from the model and waits for the user. False when the run ended here.</summary>
    private async Task<bool> AgreePlanAsync(CancellationToken ct)
    {
        var (plan, leftOut) = await RequestPlanAsync(ct);
        run.PlanJson = JsonSerializer.Serialize(plan, Json);
        await AddStepAsync(WorkspaceStepKind.Plan, $"Plan ready: {plan.Count} files", detail: run.PlanJson);
        if (leftOut.Count > 0)
            await AddStepAsync(WorkspaceStepKind.Note, "Left out of the plan, because these paths are not allowed: " + string.Join(", ", leftOut));

        registry.Publish(run.Id, new WorkspaceEvent("plan", new { files = plan }));
        await SetStateAsync(WorkspaceRunStatus.AwaitingPlanApproval);

        var approved = await registry.WaitForPlanApprovalAsync(run.Id, TimeSpan.FromMinutes(options.PlanApprovalMinutes), ct);
        if (approved is null)
        {
            await AddStepAsync(WorkspaceStepKind.Note, "The plan was not approved in time.");
            await FinishAsync(WorkspaceRunStatus.Cancelled, "Plan approval timed out.");
            return false;
        }

        // The user may have changed the plan, so use the approved one and not the one from the model.
        run.PlanJson = approved;
        _plan = (JsonSerializer.Deserialize<List<WorkspacePlanItem>>(approved, Json) ?? [])
            .Select(item => item with { Path = ToProjectRelative(item.Path) }).ToList();
        await SetStateAsync(WorkspaceRunStatus.Running);
        await AddStepAsync(WorkspaceStepKind.Note, "Plan approved. Building files one at a time.");
        return true;
    }

    private async Task<(IReadOnlyList<WorkspacePlanItem> Plan, IReadOnlyList<string> LeftOut)> RequestPlanAsync(CancellationToken ct)
    {
        var tree = files.BuildTreeSnapshot(_project, 4_000);
        var turn = $"PROJECT FILES:\n{(tree.Length == 0 ? "(empty project)" : tree)}\n\n{prompts.PlanPrompt()}";
        var problem = string.Empty;

        for (var attempt = 0; attempt < MaxBadReplies; attempt++)
        {
            var (text, complete) = await AskAsync(turn + problem, ct);
            var parsed = WorkspaceActionParser.Parse(text, complete);
            if (parsed.Action?.Kind != WorkspaceActionKind.Plan)
            {
                problem = $"\n\nYour previous reply was not a plan. {parsed.Error} Reply with one PLAN action only.";
                continue;
            }

            var plan = new List<WorkspacePlanItem>();
            var leftOut = new List<string>();
            foreach (var item in parsed.Action.Plan ?? [])
            {
                if (item.Path.EndsWith('/') || plan.Count >= options.MaxFilesPerBuild)
                    continue;

                try
                {
                    // Validate through the same resolver used for writes.
                    var path = ToProjectRelative(item.Path);
                    if (path != "." && !plan.Any(p => p.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
                        plan.Add(new WorkspacePlanItem(path, item.Purpose));
                }
                catch (WorkspaceException)
                {
                    leftOut.Add(item.Path);
                }
            }

            if (plan.Count > 0)
                return (plan, leftOut);
            problem = $"\n\nThese paths are not allowed: {string.Join(", ", leftOut)}. Reply with a PLAN that uses other paths.";
        }

        throw new WorkspaceException(502, "The model did not produce a usable build plan.");
    }

    /* ---------------------------------------------------------------------- loop */

    private async Task WorkAsync(CancellationToken ct)
    {
        var observation = run.Mode == WorkspaceRunMode.Build
            ? "Start with the first unchecked file in the plan. Write it completely."
            : "Inspect the project if needed, then perform the requested change.";

        var deadline = DateTimeOffset.UtcNow.AddMinutes(options.MaxRunMinutes);
        string? correction = null;
        string? lastSignature = null;
        var badReplies = 0;
        var errors = 0;
        var doneNudges = 0;
        var changed = false;
        var noOps = 0;

        for (var executed = 0; executed < options.MaxSteps && DateTimeOffset.UtcNow < deadline;)
        {
            ct.ThrowIfCancellationRequested();

            var nextFile = NextFile();
            var turn = prompts.TurnPrompt(
                files.BuildTreeSnapshot(_project, 2_000), _plan, _completed, _recent, observation, nextFile, _draft?.Path, correction);
            var (text, complete) = await AskAsync(turn, ct);

            var parsed = WorkspaceActionParser.Parse(text, complete);
            if (parsed.Action is not { } action)
            {
                await AddStepAsync(WorkspaceStepKind.Error, parsed.Error ?? "Unreadable model reply.", detail: parsed.Raw);
                if (++badReplies >= MaxBadReplies)
                    throw new WorkspaceException(502, "The model could not produce a valid action after three attempts.");
                correction = prompts.CorrectionPrompt(parsed.Error ?? "It was not an action.");
                continue;
            }

            correction = null;
            badReplies = 0;
            executed++;

            var signature = $"{action.Kind}|{action.Path}|{action.To}|{action.Query}|{action.Content}";
            var repeated = signature == lastSignature;
            lastSignature = signature;
            if ((_actions[signature] = _actions.GetValueOrDefault(signature) + 1) > MaxSameAction)
            {
                await AddStepAsync(WorkspaceStepKind.Error, "The model repeated the same action without progress.");
                await FinishAsync(WorkspaceRunStatus.Failed,
                    "Stopped because the model repeated the same action. Send a more specific instruction to continue.");
                return;
            }

            // A small model often repeats PLAN after the plan was approved. Nudge it to the next file.
            if (action.Kind == WorkspaceActionKind.Plan && _plan is { Count: > 0 })
            {
                _shown = null;
                observation = nextFile is null
                    ? "The plan is already approved and every file exists. Reply with ACTION: DONE."
                    : $"PLAN is already approved. Do not send PLAN again. Write {nextFile} now: " +
                      $"ACTION: WRITE, PATH: {nextFile}, CONTENT:, then a final <<<END>>> line.";
                await AddStepAsync(WorkspaceStepKind.Error, "Ignored a repeated PLAN action.", detail: observation);
                Remember(action, observation);
                continue;
            }

            if (action.Kind == WorkspaceActionKind.Done)
            {
                if ((_draft?.Path ?? nextFile) is { } missing && doneNudges++ < 2)
                {
                    _shown = null;
                    observation = _draft is not null
                        ? "DONE is premature. " + prompts.ContinuePrompt(_draft.Path, _draft.Content)
                        : $"DONE is premature: the plan still lists {missing}. " +
                          $"Write it now with ACTION: WRITE, PATH: {missing}, CONTENT:, then <<<END>>>. " +
                          "Only reply DONE again if you intentionally skipped that file.";
                    await AddStepAsync(WorkspaceStepKind.Error, $"DONE ignored: {missing} is not finished.", detail: observation);
                    Remember(action, observation);
                    continue;
                }

                // Small models like to claim success at once, without having looked at a single file.
                if (executed == 1)
                {
                    observation = "DONE is premature: nothing was read or changed yet, so the request is not done. " +
                                  "Start with ACTION: READ and the PATH of the file that matters.";
                    await AddStepAsync(WorkspaceStepKind.Error, "DONE ignored: nothing was done yet.", detail: observation);
                    Remember(action, observation);
                    continue;
                }

                await AddStepAsync(WorkspaceStepKind.Note, string.IsNullOrWhiteSpace(action.Summary) ? "Run complete" : action.Summary,
                    detail: action.Summary);
                if (!changed)
                    await AddStepAsync(WorkspaceStepKind.Note, "No files were changed in this run.");
                if (_draft is null)
                    await FinishAsync(WorkspaceRunStatus.Completed);
                else
                    await FinishAsync(WorkspaceRunStatus.Failed, $"The model did not finish {_draft.Path}, so that file was not saved.");
                return;
            }

            await AddStepAsync(
                WorkspaceStepKind.Action,
                DescribeAction(action),
                action.Path,
                action.Kind is WorkspaceActionKind.Write or WorkspaceActionKind.Append ? null : parsed.Raw);

            try
            {
                var result = await ExecuteAsync(action, parsed.Cut, repeated, ct);
                errors = 0;
                observation = Limit(result.Observation);

                if (result.FilePath is not null &&
                    action.Kind is WorkspaceActionKind.Write or WorkspaceActionKind.Append or WorkspaceActionKind.Move)
                {
                    _completed.Add(WorkspacePromptBuilder.Normalize(result.FilePath));
                }

                if (result.Change is not null)
                {
                    noOps = 0;
                    doneNudges = 0;
                    changed = true;
                    ForgetReads();
                    await AddStepAsync(
                        WorkspaceStepKind.File,
                        files.BuildChangeSummary(result.Change),
                        result.FilePath,
                        JsonSerializer.Serialize(result.Change, Json));
                    registry.Publish(run.Id, new WorkspaceEvent("file", new { path = result.FilePath, change = result.Change }));
                }
                else if (repeated)
                {
                    observation += "\nYou already did this. Do something else, or reply with ACTION: DONE.";
                }

                if (parsed.HasMore)
                    observation += "\nOnly your first action was used. Send the next action now, one per reply.";

                await AddStepAsync(WorkspaceStepKind.Observation, observation);

                if (result.Stop is not null)
                {
                    await FinishAsync(WorkspaceRunStatus.Failed, result.Stop);
                    return;
                }

                if (result.NoOp && ++noOps >= 2 && NextFile() is null && _draft is null)
                {
                    await AddStepAsync(WorkspaceStepKind.Note, "Stopped: the model kept rewriting the same content.");
                    await FinishAsync(WorkspaceRunStatus.Completed);
                    return;
                }
            }
            catch (Exception ex) when (ex is WorkspaceException or IOException or UnauthorizedAccessException)
            {
                var message = files.Describe(ex).Message;
                observation = "ERROR: " + message;
                await AddStepAsync(WorkspaceStepKind.Error, observation, action.Path);
                if (++errors >= MaxErrorsInARow)
                {
                    await FinishAsync(WorkspaceRunStatus.Failed, $"Stopped after {errors} failed actions in a row. The last problem: {message}");
                    return;
                }
            }

            Remember(action, observation);

            if (_plan is { Count: > 0 } && _draft is null && NextFile() is null)
            {
                await AddStepAsync(WorkspaceStepKind.Note, "All planned files have been created.");
                await FinishAsync(WorkspaceRunStatus.Completed);
                return;
            }
        }

        await FinishAsync(WorkspaceRunStatus.Failed, "Stopped after reaching the run limit. Send another message to continue.");
    }

    /// <summary>One model call. Complete is false when the reply was cut off by a limit.</summary>
    private async Task<(string Text, bool Complete)> AskAsync(string turn, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            (var model, _contextSize) = await loadedModel(ct);
            if (run.ModelSlug != model)
            {
                var switched = run.ModelSlug is not null;
                run.ModelSlug = model;
                if (switched)
                    await AddStepAsync(WorkspaceStepKind.Note, $"The model was changed to {model}. Continuing with it.");
            }

            var room = _contextSize - WorkspacePromptBuilder.EstimateTokens(_systemPrompt) - WorkspacePromptBuilder.EstimateTokens(turn) - 64;
            if (room < 512)
                throw TooLong();

            var request = new CompletionRequest
            {
                Model = model,
                Messages = [new ChatTurn("system", _systemPrompt), new ChatTurn("user", turn)],
                Temperature = options.Temperature,
                MaxTokens = Math.Min(options.MaxOutputTokens, room),
                TopP = options.TopP,
                EnableThinking = false
            };

            var reply = new StringBuilder();
            string? finish = null;
            int promptTokens = 0, completionTokens = 0;
            try
            {
                await foreach (var delta in llama.StreamAsync(request, ct))
                {
                    if (delta.Text is not null)
                    {
                        reply.Append(delta.Text);
                        registry.Publish(run.Id, new WorkspaceEvent("delta", Text: delta.Text));
                    }

                    finish = delta.FinishReason ?? finish;
                    promptTokens = delta.PromptTokens ?? promptTokens;
                    completionTokens = delta.CompletionTokens ?? completionTokens;
                }
                return (reply.ToString(), finish == "stop");
            }
            catch (LlamaException ex) when (ex.StatusCode == 400 && ex.Message.Contains("context", StringComparison.OrdinalIgnoreCase))
            {
                throw TooLong();
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException
                                           or LlamaException { StatusCode: LlamaException.Interrupted or 503 })
            {
                // The model was stopped or switched, or llama-server crashed. The next attempt waits for a model that is loading.
                logger.LogWarning(ex, "Workspace run {RunId} lost the model", run.Id);
                if (attempt >= MaxAttempts)
                    throw new WorkspaceException(502, "The model stopped answering. Load it again in Models, then send another message to continue.");
                await AddStepAsync(WorkspaceStepKind.Error, "The connection to the model was lost. Trying again.");
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
            finally
            {
                run.PromptTokens += promptTokens;
                run.CompletionTokens += completionTokens;
            }
        }

        static WorkspaceException TooLong() => new(413,
            "The request does not fit in the model's context. Shorten it, or raise Context size in Settings and reload the model.");
    }

    /* ------------------------------------------------------------------- actions */

    private async Task<WorkspaceActionResult> ExecuteAsync(WorkspaceAction action, bool cut, bool repeated, CancellationToken ct)
    {
        // The next prompt shows the result of this action instead of the file.
        var shown = _shown;
        _shown = null;

        switch (action.Kind)
        {
            case WorkspaceActionKind.List:
            {
                var entries = files.List(ToWorkspace(action.Path));
                if (entries.Count == 0)
                    return new WorkspaceActionResult("The folder is empty.");

                var lines = entries.Take(200).Select(e =>
                    e.IsDirectory ? Display(e.Path) + "/" : $"{Display(e.Path)} ({FormatBytes(e.Bytes)})");
                return new WorkspaceActionResult(string.Join("\n", lines));
            }

            case WorkspaceActionKind.Read:
            {
                var path = ToProjectRelative(action.Path);
                var file = files.Read(files.ToWorkspacePath(_project, path));
                if (Show(path, file) is { } text)
                    return new WorkspaceActionResult($"CONTENT of {path}:\n{text}");

                return new WorkspaceActionResult(
                    $"START of {path} (the whole file is {file.Bytes} bytes and does not fit):\n" +
                    $"{WorkspacePromptBuilder.CutToTokens(PlainLines(file.Content), FileBudget)}\n(cut here)\n" +
                    "You have not seen the whole file, so you cannot WRITE it. APPEND can add to its end, and new code can go in a new file.");
            }

            case WorkspaceActionKind.Write:
            case WorkspaceActionKind.Append:
                return await WriteAsync(action, cut, repeated, shown, ct);

            case WorkspaceActionKind.Mkdir:
            {
                var path = ToProjectRelative(action.Path);
                files.CreateDirectory(files.ToWorkspacePath(_project, path));
                return new WorkspaceActionResult($"OK: created folder {path}/.");
            }

            case WorkspaceActionKind.Move:
            {
                var from = ToProjectRelative(action.Path);
                var to = ToProjectRelative(action.To);
                if (from == "." || to == ".")
                    throw new WorkspaceException(400, "The project folder itself cannot be moved or replaced.");

                var change = await files.MoveAsync(
                    files.ToWorkspacePath(_project, from),
                    files.ToWorkspacePath(_project, to),
                    _project, run.UserId, run.Id, ct);
                return new WorkspaceActionResult($"OK: moved {from} to {to}.", change, to);
            }

            case WorkspaceActionKind.Delete:
            {
                var path = ToProjectRelative(action.Path);
                var change = await files.DeleteAsync(
                    files.ToWorkspacePath(_project, path), null, _project, run.UserId, run.Id, ct);
                return new WorkspaceActionResult($"OK: deleted {path} (moved to trash, undo is available).", change, path);
            }

            case WorkspaceActionKind.Search:
            {
                var scope = ToProjectRelative(action.Path);
                var hits = files.Search(_project, action.Query ?? string.Empty, scope == "." ? null : scope);
                if (hits.Count == 0)
                    return new WorkspaceActionResult("No matches.");

                return new WorkspaceActionResult(string.Join("\n", hits.Take(40).Select(h => $"{Display(h.Path)}:{h.Line}: {h.Preview}")));
            }

            default:
                return new WorkspaceActionResult(
                    "PLAN is only used in build mode. Make the requested change with READ, WRITE and the other actions.");
        }
    }

    private async Task<WorkspaceActionResult> WriteAsync(
        WorkspaceAction action, bool cut, bool repeated, (string Path, string Hash)? shown, CancellationToken ct)
    {
        var path = ToProjectRelative(action.Path);
        var target = files.ToWorkspacePath(_project, path);
        var kind = action.Kind;
        var content = action.Content ?? string.Empty;
        var exists = files.FileExists(target);

        // APPEND after a reply that was cut off carries on with the part that was kept.
        if (kind == WorkspaceActionKind.Append && _draft is { } draft && draft.Path == path)
        {
            kind = draft.Kind;
            content = WorkspaceActionParser.JoinParts(draft.Content, content);
            repeated = false;
        }

        if (cut)
        {
            if (++_cutReplies >= MaxCutReplies)
                return new WorkspaceActionResult($"{path} is still not finished.",
                    Stop: $"The model could not finish {path}, so that file was not saved. Ask for smaller files.");

            // Half a new version of an existing file is worth nothing: the model can no longer see the old one.
            if (content.Length == 0 || (kind == WorkspaceActionKind.Write && exists))
                return new WorkspaceActionResult(
                    $"Your reply was too long and was cut off, so {path} was not changed. " +
                    "Make a smaller change, or put part of the code in a new file.");

            _draft = new Draft(path, kind, content);
            return new WorkspaceActionResult(prompts.ContinuePrompt(path, content));
        }

        WorkspaceChangeInfo change;
        if (kind == WorkspaceActionKind.Append)
        {
            if (repeated)
                return new WorkspaceActionResult($"OK: that text is already at the end of {path}. Do not add it again.", null, path, NoOp: true);

            change = await files.AppendAsync(target, content, _project, run.UserId, run.Id, ct);
        }
        else
        {
            var current = exists ? files.Read(target) : null;
            if (current is not null && !string.IsNullOrWhiteSpace(current.Content))
            {
                if (!current.Truncated && PlainLines(current.Content).TrimEnd('\n') == content.TrimEnd('\n'))
                {
                    if (_draft?.Path == path)
                        _draft = null;
                    return new WorkspaceActionResult($"OK: {path} already has that content. Do not write it again.", null, path, NoOp: true);
                }

                if (string.IsNullOrWhiteSpace(content))
                    return new WorkspaceActionResult($"The content was empty, so {path} was not changed. Use DELETE to remove a file.");

                // Never replace a file the model cannot see now: it would drop everything it does not remember.
                if (shown != (path, current.Hash))
                {
                    if (Show(path, current) is not { } text)
                        return new WorkspaceActionResult(
                            $"{path} already exists and is too long ({current.Bytes} bytes) to rewrite safely, so it was not changed. " +
                            "Use APPEND to add to its end, or put new code in a new file.");

                    return new WorkspaceActionResult(
                        $"{path} already exists, so it was not changed yet. CONTENT of {path}:\n{text}\n" +
                        $"Now send WRITE for {path} again with the complete new file. Keep everything the request does not change.");
                }
            }

            change = await files.WriteAsync(target, content, current?.Hash, _project, run.UserId, run.Id, manual: false, ct);
        }

        if (_draft?.Path == path)
            _draft = null;
        _cutReplies = 0;
        return new WorkspaceActionResult(
            $"OK: {(change.Kind == "Create" ? "created" : "wrote")} {path} ({change.Bytes} bytes).", change, path);
    }

    /// <summary>The whole text for the prompt, or null when it does not fit. Allows WRITE for this version of the file.</summary>
    private string? Show(string path, WorkspaceFileContent file)
    {
        var text = PlainLines(file.Content);
        if (file.Truncated || WorkspacePromptBuilder.EstimateTokens(text) > FileBudget)
            return null;

        _shown = (path, file.Hash);
        return text;
    }

    private int FileBudget => WorkspacePromptBuilder.FileBudget(
        _contextSize, _systemPrompt, _plan is null ? string.Empty : WorkspacePromptBuilder.PlanText(_plan, _completed));

    /// <summary>Keeps long lists inside the prompt. File content is already checked against the same budget.</summary>
    private string Limit(string observation)
    {
        var text = WorkspacePromptBuilder.CutToTokens(observation, FileBudget + 300);
        return text.Length == observation.Length ? text : text + "\n(cut here)";
    }

    private static string PlainLines(string text) => text.Replace("\r\n", "\n");

    /* ------------------------------------------------------------------- helpers */

    private string? NextFile()
        => _plan?.Select(item => item.Path).FirstOrDefault(path => !_completed.Contains(WorkspacePromptBuilder.Normalize(path)));

    private void Remember(WorkspaceAction action, string observation)
    {
        _recent.Enqueue($"{DescribeAction(action)}: {WorkspaceText.Fit(observation.Split('\n')[0], 160)}");
        while (_recent.Count > 3)
            _recent.Dequeue();
    }

    /// <summary>After a change it is fine to look again, but writing the same text once more is still a loop.</summary>
    private void ForgetReads()
    {
        foreach (var signature in _actions.Keys.Where(k => !k.StartsWith("Write|") && !k.StartsWith("Append|")).ToList())
            _actions.Remove(signature);
    }

    private async Task AddStepAsync(WorkspaceStepKind kind, string summary, string? path = null, string? detail = null)
    {
        var step = new WorkspaceStep
        {
            RunId = run.Id,
            Index = _stepIndex++,
            Kind = kind,
            Path = path is null ? null : WorkspaceText.Fit(path, 500),
            Summary = WorkspaceText.Fit(summary, 1_000),
            Detail = detail is null ? null : WorkspaceText.Fit(detail, 20_000)
        };
        await save(step);

        registry.Publish(run.Id, new WorkspaceEvent("step", new
        {
            id = step.Id,
            index = step.Index,
            kind = kind.ToString().ToLowerInvariant(),
            path = step.Path,
            summary = step.Summary,
            detail = step.Detail,
            createdAt = step.CreatedAt
        }, StepIndex: step.Index));
    }

    private async Task SetStateAsync(WorkspaceRunStatus status, string? error = null)
    {
        run.Status = status;
        run.Error = error is null ? null : WorkspaceText.Fit(error, 2_000);
        await save(null);

        registry.Publish(run.Id, new WorkspaceEvent("state", new
        {
            status = status.ToString(),
            error = run.Error,
            promptTokens = run.PromptTokens,
            completionTokens = run.CompletionTokens
        }));
    }

    private async Task FinishAsync(WorkspaceRunStatus status, string? error = null)
    {
        run.CompletedAt = DateTimeOffset.UtcNow;
        await SetStateAsync(status, error);
        registry.Publish(run.Id, new WorkspaceEvent("done", new { status = status.ToString(), error = run.Error }));
    }

    private string ToWorkspace(string? actionPath) => files.ToWorkspacePath(_project, ToProjectRelative(actionPath));

    /// <summary>
    /// Checked path relative to the project, "." for the project itself. Small models often repeat the project
    /// name; it is dropped, unless the project has a folder with that name.
    /// </summary>
    private string ToProjectRelative(string? actionPath)
    {
        var full = files.ToWorkspacePath(_project, actionPath);
        if (full == _project)
            return ".";

        var path = Display(full);
        var name = _project.Split('/')[^1];
        if (!path.Equals(name, StringComparison.OrdinalIgnoreCase) && !path.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase))
            return path;

        var inside = $"{_project}/{name}";
        if (files.FolderExists(inside) || files.FileExists(inside))
            return path;
        return path.Length == name.Length ? "." : path[(name.Length + 1)..];
    }

    private string Display(string workspacePath)
        => workspacePath.StartsWith(_project + "/", StringComparison.Ordinal) ? workspacePath[(_project.Length + 1)..] : workspacePath;

    private static string DescribeAction(WorkspaceAction action) => action.Kind switch
    {
        WorkspaceActionKind.List => $"List {action.Path ?? "."}",
        WorkspaceActionKind.Read => $"Read {action.Path}",
        WorkspaceActionKind.Write => $"Write {action.Path}",
        WorkspaceActionKind.Append => $"Append {action.Path}",
        WorkspaceActionKind.Mkdir => $"Create folder {action.Path}",
        WorkspaceActionKind.Move => $"Move {action.Path} to {action.To}",
        WorkspaceActionKind.Delete => $"Delete {action.Path}",
        WorkspaceActionKind.Search => $"Search \"{action.Query}\"",
        WorkspaceActionKind.Plan => "Plan",
        WorkspaceActionKind.Done => "Done",
        _ => action.Kind.ToString()
    };

    private static string FormatBytes(long bytes) => bytes switch
    {
        < 1_024 => $"{bytes} B",
        < 1_048_576 => $"{bytes / 1_024.0:0.#} KB",
        _ => $"{bytes / 1_048_576.0:0.#} MB"
    };
}
