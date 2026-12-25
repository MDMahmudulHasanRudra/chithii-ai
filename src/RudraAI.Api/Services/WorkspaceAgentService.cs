using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

public sealed record WorkspaceActionResult(
    string Observation,
    WorkspaceChangeInfo? Change,
    string? FilePath,
    bool NoOp = false);

/// <summary>
/// Executes one workspace run: asks the model for tagged actions, validates and applies
/// them through <see cref="WorkspaceFileService"/>, and feeds observations back until DONE.
/// </summary>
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
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly WorkspaceOptions _options = options.Value;

    public async Task RunAsync(Guid runId, CancellationToken ct)
    {
        var run = await db.WorkspaceRuns.FirstOrDefaultAsync(r => r.Id == runId, ct);
        if (run is null)
            return;

        if (run.Status is WorkspaceRunStatus.Cancelled or WorkspaceRunStatus.Completed or WorkspaceRunStatus.Failed)
            return;

        var project = files.NormalizeProject(run.ProjectPath);
        if (!string.Equals(project, run.ProjectPath, StringComparison.Ordinal))
        {
            run.ProjectPath = project;
            await db.SaveChangesAsync(ct);
        }

        var stepIndex = await db.WorkspaceSteps
            .Where(s => s.RunId == runId)
            .Select(s => (int?)s.Index)
            .MaxAsync(ct) ?? -1;
        stepIndex++;

        var recent = new Queue<string>();
        var completed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var promptTokens = 0;
        var completionTokens = 0;

        async Task AddStepAsync(WorkspaceStepKind kind, string summary, string? path = null, string? detail = null)
        {
            var step = new WorkspaceStep
            {
                RunId = runId,
                Index = stepIndex++,
                Kind = kind,
                Path = path,
                Summary = Truncate(summary, 1_000),
                Detail = detail is null ? null : Truncate(detail, 20_000)
            };

            db.WorkspaceSteps.Add(step);
            await db.SaveChangesAsync(CancellationToken.None);

            registry.Publish(runId, new WorkspaceEvent("step", new
            {
                id = step.Id,
                index = step.Index,
                kind = kind.ToString().ToLowerInvariant(),
                path = step.Path,
                summary = step.Summary,
                detail = step.Detail,
                createdAt = step.CreatedAt
            }));
        }

        async Task SetStateAsync(WorkspaceRunStatus status, string? error = null, bool terminal = false)
        {
            run.Status = status;
            run.Error = error;
            run.PromptTokens = promptTokens;
            run.CompletionTokens = completionTokens;
            if (terminal)
                run.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);

            registry.Publish(runId, new WorkspaceEvent("state", new
            {
                status = status.ToString(),
                error,
                promptTokens,
                completionTokens
            }));
        }

        try
        {
            run.StartedAt = DateTimeOffset.UtcNow;
            await SetStateAsync(run.Mode == WorkspaceRunMode.Build
                ? WorkspaceRunStatus.Planning
                : WorkspaceRunStatus.Running);

            var status = manager.Status;
            if (!status.Running || status.ModelSlug is null)
                throw new WorkspaceException(409, "No model is loaded. Open Models and load one first.");

            await manager.WaitUntilReadyAsync(ct);
            status = manager.Status;
            run.ModelSlug = status.ModelSlug;

            var systemPrompt = prompts.SystemPrompt(project, run.Mode, run.Prompt);
            IReadOnlyList<WorkspacePlanItem>? plan = null;

            if (run.Mode == WorkspaceRunMode.Build)
            {
                plan = await RequestPlanAsync(run, systemPrompt, project, ct);
                run.PlanJson = JsonSerializer.Serialize(plan, Json);
                await SetStateAsync(WorkspaceRunStatus.AwaitingPlanApproval);
                await AddStepAsync(WorkspaceStepKind.Plan, $"Plan ready: {plan.Count} files", detail: run.PlanJson);

                registry.Publish(runId, new WorkspaceEvent("plan", new { files = plan }));

                var approved = await registry.WaitForPlanApprovalAsync(
                    runId, TimeSpan.FromMinutes(_options.PlanApprovalMinutes), ct);

                if (!approved)
                {
                    ct.ThrowIfCancellationRequested();
                    await AddStepAsync(WorkspaceStepKind.Note, "The plan was not approved in time.");
                    await SetStateAsync(WorkspaceRunStatus.Cancelled, "Plan approval timed out.", terminal: true);
                    registry.Publish(runId, new WorkspaceEvent("done", new { status = "Cancelled" }));
                    return;
                }

                plan = LoadPlan(run);
                await SetStateAsync(WorkspaceRunStatus.Running);
                await AddStepAsync(WorkspaceStepKind.Note, "Plan approved. Building files one at a time.");
            }

            var observation = run.Mode == WorkspaceRunMode.Build
                ? "Start with the first unchecked file in the plan. Write it completely."
                : "Inspect the project if needed, then perform the requested change.";

            var deadline = DateTimeOffset.UtcNow.AddMinutes(_options.MaxRunMinutes);
            var parseFailures = 0;
            var executed = 0;
            var stalls = 0;
            var doneNudges = 0;
            string? lastSignature = null;
            var repeats = 0;

            while (executed < _options.MaxSteps && DateTimeOffset.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();

                var tree = files.BuildTreeSnapshot(project, 3_000);
                var nextFile = NextFile(plan, completed);
                var turn = prompts.TurnPrompt(tree, plan, completed, recent, observation, nextFile);

                var request = new CompletionRequest
                {
                    Model = run.ModelSlug!,
                    Messages =
                    [
                        new ChatTurn("system", systemPrompt),
                        new ChatTurn("user", turn)
                    ],
                    Temperature = _options.Temperature,
                    MaxTokens = _options.MaxOutputTokens,
                    TopP = _options.TopP,
                    EnableThinking = false
                };

                var reply = new StringBuilder();
                await foreach (var delta in llama.StreamAsync(request, ct))
                {
                    if (delta.Text is not null)
                    {
                        reply.Append(delta.Text);
                        registry.Publish(runId, new WorkspaceEvent("delta", Text: delta.Text));
                    }

                    if (delta.PromptTokens is int pt)
                        promptTokens = pt;
                    if (delta.CompletionTokens is int ctTokens)
                        completionTokens = ctTokens;
                }

                var parsed = WorkspaceActionParser.Parse(reply.ToString());
                if (!parsed.Ok || parsed.Action is null)
                {
                    parseFailures++;
                    await AddStepAsync(WorkspaceStepKind.Error, parsed.Error ?? "Unreadable model reply.");
                    observation = "The previous reply could not be used: " + parsed.Error;
                    recent.Enqueue(observation);
                    Trim(recent);
                    if (parseFailures >= 3)
                        throw new WorkspaceException(502, "The model could not produce a valid action after three attempts.");
                    continue;
                }

                parseFailures = 0;
                var action = parsed.Action;

                var signature = $"{action.Kind}|{action.Path}|{action.Query}|{action.Content}";
                if (signature == lastSignature)
                {
                    repeats++;
                }
                else
                {
                    repeats = 0;
                    lastSignature = signature;
                }

                if (repeats >= 3)
                {
                    await AddStepAsync(WorkspaceStepKind.Error, "The model repeated the same action without progress.");
                    await SetStateAsync(
                        WorkspaceRunStatus.Failed,
                        "Stopped because the model repeated the same action. Send a more specific instruction to continue.",
                        terminal: true);
                    registry.Publish(runId, new WorkspaceEvent("done", new { status = "Failed" }));
                    return;
                }

                // A small model often repeats PLAN after the plan was approved. Nudge it to the
                // next file instead of executing a no-op, and abort if it never recovers.
                if (action.Kind == WorkspaceActionKind.Plan && plan is { Count: > 0 })
                {
                    stalls++;
                    observation = nextFile is null
                        ? "The plan is already approved and every file exists. Reply with ACTION: DONE."
                        : $"PLAN is already approved. Do not send PLAN again. Write {nextFile} now: " +
                          $"ACTION: WRITE, PATH: {nextFile}, CONTENT:, then a final <<<END>>> line.";

                    await AddStepAsync(WorkspaceStepKind.Error, "Ignored a repeated PLAN action.", detail: observation);
                    recent.Enqueue(observation);
                    Trim(recent);
                    executed++;

                    if (stalls >= 4)
                        throw new WorkspaceException(502,
                            $"The model kept planning instead of writing {nextFile ?? "the remaining files"}.");

                    continue;
                }

                if (action.Kind == WorkspaceActionKind.Done)
                {
                    if (run.Mode == WorkspaceRunMode.Build && nextFile is not null && doneNudges < 2)
                    {
                        doneNudges++;
                        observation = $"DONE is premature: the plan still lists {nextFile}. " +
                                      $"Write it now with ACTION: WRITE, PATH: {nextFile}, CONTENT:, then <<<END>>>. " +
                                      "Only reply DONE again if you intentionally skipped that file.";
                        await AddStepAsync(WorkspaceStepKind.Error, $"DONE ignored: {nextFile} is still planned.", detail: observation);
                        recent.Enqueue(observation);
                        Trim(recent);
                        executed++;
                        continue;
                    }

                    await AddStepAsync(WorkspaceStepKind.Note, action.Summary ?? "Run complete");
                    await SetStateAsync(WorkspaceRunStatus.Completed, terminal: true);
                    registry.Publish(runId, new WorkspaceEvent("done", new { status = "Completed" }));
                    return;
                }

                await AddStepAsync(
                    WorkspaceStepKind.Action,
                    DescribeAction(action),
                    action.Path,
                    action.Kind is WorkspaceActionKind.Write or WorkspaceActionKind.Append ? null : parsed.Raw);

                try
                {
                    var result = await ExecuteAsync(run, action, project, ct);
                    observation = result.Observation;

                    if (result.NoOp)
                    {
                        stalls++;
                        await AddStepAsync(WorkspaceStepKind.Observation, observation);
                        recent.Enqueue(observation);
                        Trim(recent);
                        executed++;

                        if (stalls >= 2)
                        {
                            await AddStepAsync(WorkspaceStepKind.Note, "Stopped: the model kept rewriting the same content.");
                            await SetStateAsync(WorkspaceRunStatus.Completed, terminal: true);
                            registry.Publish(runId, new WorkspaceEvent("done", new { status = "Completed" }));
                            return;
                        }

                        continue;
                    }

                    if (result.Change is not null)
                    {
                        stalls = 0;
                        await AddStepAsync(
                            WorkspaceStepKind.File,
                            files.BuildChangeSummary(result.Change),
                            result.FilePath,
                            JsonSerializer.Serialize(result.Change, Json));

                        registry.Publish(runId, new WorkspaceEvent("file", new
                        {
                            path = result.FilePath,
                            change = result.Change
                        }));
                    }

                    if (result.FilePath is not null &&
                        action.Kind is WorkspaceActionKind.Write or WorkspaceActionKind.Append or WorkspaceActionKind.Move)
                    {
                        completed.Add(WorkspacePromptBuilder.Normalize(result.FilePath));
                    }

                    await AddStepAsync(WorkspaceStepKind.Observation, observation);
                }
                catch (WorkspaceException ex)
                {
                    observation = "ERROR: " + ex.Message;
                    await AddStepAsync(WorkspaceStepKind.Error, observation, action.Path);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    observation = "ERROR: " + ex.Message;
                    await AddStepAsync(WorkspaceStepKind.Error, observation, action.Path);
                }

                recent.Enqueue(observation);
                Trim(recent);
                executed++;

                if (plan is { Count: > 0 } && plan.All(item =>
                        completed.Contains(WorkspacePromptBuilder.Normalize(item.Path))))
                {
                    await AddStepAsync(WorkspaceStepKind.Note, "All planned files have been created.");
                    await SetStateAsync(WorkspaceRunStatus.Completed, terminal: true);
                    registry.Publish(runId, new WorkspaceEvent("done", new { status = "Completed" }));
                    return;
                }
            }

            const string limitError = "Stopped after reaching the run limit. Send another message to continue.";
            await SetStateAsync(WorkspaceRunStatus.Failed, limitError, terminal: true);
            registry.Publish(runId, new WorkspaceEvent("done", new { status = "Failed", error = limitError }));
        }
        catch (OperationCanceledException)
        {
            logger.LogInformation("Workspace run {RunId} cancelled", runId);
            run.CompletedAt = DateTimeOffset.UtcNow;
            run.Status = WorkspaceRunStatus.Cancelled;
            run.Error = "Cancelled.";
            await db.SaveChangesAsync(CancellationToken.None);
            registry.Publish(runId, new WorkspaceEvent("state", new { status = "Cancelled", error = "Cancelled." }));
            registry.Publish(runId, new WorkspaceEvent("done", new { status = "Cancelled" }));
        }
        catch (WorkspaceException ex)
        {
            logger.LogWarning(ex, "Workspace run {RunId} failed", runId);
            await SetStateAsync(WorkspaceRunStatus.Failed, ex.Message, terminal: true);
            registry.Publish(runId, new WorkspaceEvent("done", new { status = "Failed", error = ex.Message }));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Workspace run {RunId} failed unexpectedly", runId);
            var message = "The run failed: " + ex.Message;
            await SetStateAsync(WorkspaceRunStatus.Failed, message, terminal: true);
            registry.Publish(runId, new WorkspaceEvent("done", new { status = "Failed", error = message }));
        }
    }

    private async Task<IReadOnlyList<WorkspacePlanItem>> RequestPlanAsync(
        WorkspaceRun run,
        string systemPrompt,
        string project,
        CancellationToken ct)
    {
        var tree = files.BuildTreeSnapshot(project, 4_000);
        var turn = $"USER REQUEST:\n{run.Prompt}\n\nPROJECT TREE:\n{(string.IsNullOrEmpty(tree) ? "(empty project)" : tree)}\n\n{prompts.PlanPrompt()}";

        for (var attempt = 0; attempt < 3; attempt++)
        {
            var request = new CompletionRequest
            {
                Model = run.ModelSlug!,
                Messages =
                [
                    new ChatTurn("system", systemPrompt),
                    new ChatTurn("user", attempt == 0 ? turn : turn + "\n\nPrevious reply was invalid. Reply with one PLAN action only.")
                ],
                Temperature = _options.Temperature,
                MaxTokens = _options.MaxOutputTokens,
                TopP = _options.TopP,
                EnableThinking = false
            };

            var reply = new StringBuilder();
            await foreach (var delta in llama.StreamAsync(request, ct))
            {
                if (delta.Text is not null)
                {
                    reply.Append(delta.Text);
                    registry.Publish(run.Id, new WorkspaceEvent("delta", Text: delta.Text));
                }
            }

            var parsed = WorkspaceActionParser.Parse(reply.ToString());
            if (!parsed.Ok || parsed.Action is null || parsed.Action.Kind != WorkspaceActionKind.Plan)
                continue;

            var items = new List<WorkspacePlanItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in parsed.Action.Plan ?? [])
            {
                var relative = ToProjectRelative(project, item.Path);
                if (relative is "." or "" || relative.EndsWith('/') || !seen.Add(relative))
                    continue;

                // Validate through the same resolver used for writes.
                try
                {
                    _ = files.ToWorkspacePath(project, relative);
                }
                catch (WorkspaceException)
                {
                    continue;
                }

                items.Add(new WorkspacePlanItem(relative, item.Purpose));
                if (items.Count >= _options.MaxFilesPerBuild)
                    break;
            }

            if (items.Count > 0)
                return items;
        }

        throw new WorkspaceException(502, "The model did not produce a usable build plan.");
    }

    private async Task<WorkspaceActionResult> ExecuteAsync(
        WorkspaceRun run,
        WorkspaceAction action,
        string project,
        CancellationToken ct)
    {
        var userId = run.UserId;
        var runId = run.Id;

        switch (action.Kind)
        {
            case WorkspaceActionKind.List:
            {
                var wsPath = ToWorkspace(project, action.Path);
                var entries = files.List(wsPath);
                if (entries.Count == 0)
                    return new WorkspaceActionResult("The folder is empty.", null, null);

                var lines = entries.Take(200).Select(e =>
                    e.IsDirectory ? Display(project, e.Path) + "/" : $"{Display(project, e.Path)} ({FormatBytes(e.Bytes)})");
                return new WorkspaceActionResult(string.Join("\n", lines), null, null);
            }

            case WorkspaceActionKind.Read:
            {
                var content = files.Read(ToWorkspace(project, action.Path));
                var text = content.Content.Length > 4_000 ? content.Content[..4_000] : content.Content;
                var note = content.Truncated || content.Content.Length > 4_000
                    ? $"\n\n(truncated; file is {content.Bytes} bytes)"
                    : string.Empty;
                return new WorkspaceActionResult($"CONTENT of {Display(project, content.Path)}:\n{text}{note}", null, null);
            }

            case WorkspaceActionKind.Write:
            case WorkspaceActionKind.Append:
            {
                var relative = ToProjectRelative(project, action.Path);
                var wsPath = files.ToWorkspacePath(project, relative);

                if (action.Kind == WorkspaceActionKind.Write)
                {
                    // Re-writing identical content is a stall signal from small models.
                    try
                    {
                        if (files.Read(wsPath).Content == (action.Content ?? string.Empty))
                            return new WorkspaceActionResult(
                                $"OK: {relative} already has that content. Do not write it again; reply DONE.",
                                null,
                                relative,
                                NoOp: true);
                    }
                    catch (WorkspaceException ex) when (ex.StatusCode is 404 or 415)
                    {
                    }
                }

                var change = action.Kind == WorkspaceActionKind.Write
                    ? await files.WriteAsync(wsPath, action.Content ?? string.Empty, null, project, userId, runId, manual: false, ct)
                    : await files.AppendAsync(wsPath, action.Content ?? string.Empty, project, userId, runId, ct);

                return new WorkspaceActionResult(
                    $"OK: {(change.Kind == "Create" ? "created" : "wrote")} {relative} ({change.Bytes} bytes).",
                    change,
                    relative);
            }

            case WorkspaceActionKind.Mkdir:
            {
                var relative = ToProjectRelative(project, action.Path);
                files.CreateDirectory(files.ToWorkspacePath(project, relative));
                return new WorkspaceActionResult($"OK: created folder {relative}/.", null, null);
            }

            case WorkspaceActionKind.Move:
            {
                var from = ToProjectRelative(project, action.Path);
                var to = ToProjectRelative(project, action.To);
                var change = await files.MoveAsync(
                    files.ToWorkspacePath(project, from),
                    files.ToWorkspacePath(project, to),
                    project, userId, runId, ct);
                return new WorkspaceActionResult($"OK: moved {from} to {to}.", change, to);
            }

            case WorkspaceActionKind.Delete:
            {
                var relative = ToProjectRelative(project, action.Path);
                var change = await files.DeleteAsync(
                    files.ToWorkspacePath(project, relative), null, project, userId, runId, ct);
                return new WorkspaceActionResult($"OK: deleted {relative} (moved to trash, undo is available).", change, relative);
            }

            case WorkspaceActionKind.Search:
            {
                var scope = ToProjectRelative(project, action.Path);
                var hits = files.Search(project, action.Query ?? string.Empty, scope == "." ? null : scope);
                if (hits.Count == 0)
                    return new WorkspaceActionResult("No matches.", null, null);

                var lines = hits.Take(40).Select(h =>
                    $"{Display(project, h.Path)}:{h.Line}: {h.Preview}");
                return new WorkspaceActionResult(string.Join("\n", lines), null, null);
            }

            case WorkspaceActionKind.Plan:
                return new WorkspaceActionResult(
                    "A plan is only used in build mode before writing. Continue with the next file.",
                    null, null);

            case WorkspaceActionKind.Done:
                return new WorkspaceActionResult("Done.", null, null);

            default:
                return new WorkspaceActionResult("Unsupported action.", null, null);
        }
    }

    private static string? NextFile(IReadOnlyList<WorkspacePlanItem>? plan, IReadOnlySet<string> completed)
        => plan is { Count: > 0 }
            ? plan.Select(item => item.Path)
                .FirstOrDefault(path => !completed.Contains(WorkspacePromptBuilder.Normalize(path)))
            : null;

    private static IReadOnlyList<WorkspacePlanItem> LoadPlan(WorkspaceRun run)
    {
        if (string.IsNullOrWhiteSpace(run.PlanJson))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<WorkspacePlanItem>>(run.PlanJson, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private string ToWorkspace(string project, string? actionPath)
        => files.ToWorkspacePath(project, ToProjectRelative(project, actionPath));

    private static string ToProjectRelative(string project, string? actionPath)
    {
        var path = (actionPath ?? ".").Replace('\\', '/').Trim().Trim('`', '"', '\'');
        while (path.StartsWith("./", StringComparison.Ordinal))
            path = path[2..];

        var name = project.Split('/')[^1];
        if (path.Equals(name, StringComparison.OrdinalIgnoreCase))
            path = ".";
        else if (path.StartsWith(name + "/", StringComparison.OrdinalIgnoreCase))
            path = path[name.Length..].TrimStart('/');

        return path.Length == 0 ? "." : path;
    }

    private static string Display(string project, string workspaceRelative)
        => workspaceRelative.StartsWith(project + "/", StringComparison.Ordinal)
            ? workspaceRelative[(project.Length + 1)..]
            : workspaceRelative;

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

    private static void Trim(Queue<string> queue)
    {
        while (queue.Count > 3)
            queue.Dequeue();
    }

    private static string Truncate(string value, int limit)
        => value.Length <= limit ? value : value[..limit] + "…";
}
