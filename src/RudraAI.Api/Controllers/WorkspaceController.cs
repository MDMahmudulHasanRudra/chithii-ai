using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;
using RudraAI.Api.Services;

namespace RudraAI.Api.Controllers;

public sealed record CreateWorkspaceFolderRequest(string Path);
public sealed record WriteWorkspaceFileRequest(string Path, string Content, string? ExpectedHash, string? ProjectPath);
public sealed record RenameWorkspaceFileRequest(string Path, string To, string? ProjectPath);
public sealed record StartWorkspaceRunRequest(string ProjectPath, string Prompt, string? Mode);
public sealed record UpdateWorkspacePlanRequest(List<WorkspacePlanItem> Files);

/// <summary>Refuses a body that is far larger than any allowed file before it is read into memory.</summary>
internal sealed class WorkspaceBodyLimit(IOptions<WorkspaceOptions> options) : IResourceFilter
{
    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        // JSON can write one character as six (\u0001). The exact limit is checked when the file is written.
        if (context.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } feature)
            feature.MaxRequestBodySize = options.Value.MaxFileBytes * 6 + 65_536;
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}

[ApiController]
[Route("api/workspace")]
[Authorize(Policy = "WorkspaceAdmin")]
[TypeFilter<WorkspaceBodyLimit>]
public class WorkspaceController(
    WorkspaceFileService files,
    WorkspacePathResolver paths,
    WorkspaceRunQueue queue,
    WorkspaceRunRegistry registry,
    SettingsService settings,
    LlamaServerManager manager,
    RudraDbContext db) : ControllerBase
{
    private static readonly JsonSerializerOptions EventJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /* --------------------------------------------------------------------- files */

    [HttpGet("root")]
    public IActionResult Root() => Ok(files.GetRootInfo());

    [HttpGet("browse")]
    public IActionResult Browse([FromQuery] string? path) => Guard(() =>
        Ok(files.List(path, directoriesOnly: true)));

    [HttpPost("folders")]
    public IActionResult CreateFolder([FromBody] CreateWorkspaceFolderRequest request) => Guard(() =>
    {
        files.CreateDirectory(request.Path);
        return Ok(new { message = "Folder created.", path = paths.Normalize(request.Path) });
    });

    [HttpGet("tree")]
    public IActionResult Tree([FromQuery] string? path) => Guard(() =>
        Ok(files.List(path)));

    [HttpGet("file")]
    public IActionResult ReadFile([FromQuery] string? path) => Guard(() =>
        Ok(files.Read(path)));

    [HttpPut("file")]
    public async Task<IActionResult> WriteFile([FromBody] WriteWorkspaceFileRequest request, CancellationToken ct)
        => await GuardAsync(async () =>
        {
            var relative = paths.Normalize(request.Path);
            var project = ProjectOf(relative, request.ProjectPath);
            var change = await files.WriteAsync(
                relative, request.Content, request.ExpectedHash, project, UserId, null, manual: true, ct);
            return Ok(change);
        });

    [HttpPost("file/rename")]
    public async Task<IActionResult> RenameFile([FromBody] RenameWorkspaceFileRequest request, CancellationToken ct)
        => await GuardAsync(async () =>
        {
            var from = paths.Normalize(request.Path);
            var to = paths.Normalize(request.To);
            var change = await files.MoveAsync(from, to, ProjectOf(from, request.ProjectPath), UserId, null, ct);
            return Ok(change);
        });

    [HttpDelete("file")]
    public async Task<IActionResult> DeleteFile([FromQuery] string? path, [FromQuery] string? projectPath, CancellationToken ct)
        => await GuardAsync(async () =>
        {
            var relative = paths.Normalize(path);
            var change = await files.DeleteAsync(relative, null, ProjectOf(relative, projectPath), UserId, null, ct);
            return Ok(change);
        });

    [HttpGet("search")]
    public IActionResult Search([FromQuery] string? path, [FromQuery] string q) => Guard(() =>
        Ok(files.Search(files.NormalizeProject(path), q, null)));

    [HttpGet("changes")]
    public async Task<IActionResult> Changes([FromQuery] string? path, CancellationToken ct)
        => await GuardAsync(async () =>
        {
            var project = files.NormalizeProject(path);
            return Ok(await files.ChangesAsync(project, ct));
        });

    [HttpPost("changes/{id:guid}/undo")]
    public async Task<IActionResult> Undo(Guid id, CancellationToken ct) => await GuardAsync(async () =>
        Ok(await files.UndoAsync(id, UserId, ct)));

    /* ---------------------------------------------------------------------- runs */

    [HttpPost("runs")]
    public async Task<IActionResult> StartRun([FromBody] StartWorkspaceRunRequest request, CancellationToken ct)
        => await GuardAsync(async () =>
        {
            var project = files.NormalizeProject(request.ProjectPath);
            var absolute = paths.Resolve(project);
            if (!Directory.Exists(absolute))
                throw new WorkspaceException(404, "Project folder not found. Create it first.");

            if (string.IsNullOrWhiteSpace(request.Prompt))
                throw new WorkspaceException(400, "Describe what the agent should build or change.");

            if (!manager.Status.Running)
                throw new WorkspaceException(409, "No model is loaded. Open Models and load one first.");

            var appSettings = await settings.GetAsync(ct);
            var required = paths.Options.RequiredContextSize;
            if (appSettings.ContextSize < required)
            {
                throw new WorkspaceException(409,
                    $"The model context is {appSettings.ContextSize} tokens. The workspace agent needs at least {required}. " +
                    "Raise Context size in Settings and reload the model.");
            }

            // The model has to hold the request, the project files and its answer at the same time.
            if (WorkspacePromptBuilder.EstimateTokens(request.Prompt) > appSettings.ContextSize / 4)
                throw new WorkspaceException(400, "The request is too long for the model's context. Shorten it, or split it into several runs.");

            var active = await db.WorkspaceRuns.AnyAsync(r => r.ProjectPath == project
                && (r.Status == WorkspaceRunStatus.Queued
                    || r.Status == WorkspaceRunStatus.Planning
                    || r.Status == WorkspaceRunStatus.AwaitingPlanApproval
                    || r.Status == WorkspaceRunStatus.Running), ct);

            if (active)
                throw new WorkspaceException(409, "A run is already active in this project.");

            var mode = string.Equals(request.Mode, "build", StringComparison.OrdinalIgnoreCase)
                ? WorkspaceRunMode.Build
                : WorkspaceRunMode.Chat;

            var run = new WorkspaceRun
            {
                UserId = UserId,
                ProjectPath = project,
                Prompt = request.Prompt.Trim(),
                Mode = mode,
                Status = WorkspaceRunStatus.Queued
            };

            db.WorkspaceRuns.Add(run);
            await db.SaveChangesAsync(ct);

            if (!queue.Enqueue(run.Id))
                throw new WorkspaceException(500, "Could not queue the run.");

            return Ok(ToDto(run));
        });

    [HttpGet("runs")]
    public async Task<IActionResult> Runs([FromQuery] string? projectPath, CancellationToken ct)
        => await GuardAsync(async () =>
        {
            var project = files.NormalizeProject(projectPath);
            var runs = await db.WorkspaceRuns.AsNoTracking()
                .Where(r => r.ProjectPath == project)
                .OrderByDescending(r => r.CreatedAt)
                .Take(30)
                .ToListAsync(ct);

            return Ok(runs.Select(ToDto));
        });

    [HttpGet("runs/{id:guid}")]
    public async Task<IActionResult> Run(Guid id, CancellationToken ct) => await GuardAsync(async () =>
    {
        var run = await db.WorkspaceRuns.AsNoTracking()
            .Include(r => r.Steps)
            .FirstOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new WorkspaceException(404, "Run not found.");

        return Ok(new
        {
            run = ToDto(run),
            steps = run.Steps.OrderBy(s => s.Index).Select(ToStepDto)
        });
    });

    [HttpPost("runs/{id:guid}/plan")]
    public async Task<IActionResult> UpdatePlan(Guid id, [FromBody] UpdateWorkspacePlanRequest request, CancellationToken ct)
        => await GuardAsync(async () =>
        {
            var run = await db.WorkspaceRuns.FirstOrDefaultAsync(r => r.Id == id, ct)
                ?? throw new WorkspaceException(404, "Run not found.");

            if (run.Status != WorkspaceRunStatus.AwaitingPlanApproval)
                throw new WorkspaceException(409, "This run is not waiting for a plan.");

            var items = new List<WorkspacePlanItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in request.Files ?? [])
            {
                var relative = paths.Normalize(item.Path);
                if (relative.Length == 0 || !seen.Add(relative))
                    continue;
                _ = files.ToWorkspacePath(run.ProjectPath, relative);
                items.Add(new WorkspacePlanItem(relative, item.Purpose ?? string.Empty));
            }

            if (items.Count == 0)
                throw new WorkspaceException(400, "The plan needs at least one file.");
            if (items.Count > paths.Options.MaxFilesPerBuild)
                throw new WorkspaceException(400, $"The plan can have at most {paths.Options.MaxFilesPerBuild} files.");

            run.PlanJson = JsonSerializer.Serialize(items, EventJson);
            await db.SaveChangesAsync(ct);
            return Ok(new { files = items });
        });

    [HttpPost("runs/{id:guid}/approve")]
    public async Task<IActionResult> ApprovePlan(Guid id, CancellationToken ct) => await GuardAsync(async () =>
    {
        var run = await db.WorkspaceRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new WorkspaceException(404, "Run not found.");

        if (run.Status != WorkspaceRunStatus.AwaitingPlanApproval || run.PlanJson is null || !registry.ApprovePlan(id, run.PlanJson))
            throw new WorkspaceException(409, "This run is not waiting for a plan.");

        return Ok(new { message = "Plan approved." });
    });

    [HttpPost("runs/{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) => await GuardAsync(async () =>
    {
        var run = await db.WorkspaceRuns.FirstOrDefaultAsync(r => r.Id == id, ct)
            ?? throw new WorkspaceException(404, "Run not found.");

        // An executing run records its own end. A run that is still queued, or was left over, has to be ended here.
        if (!registry.Cancel(id))
        {
            // It may have finished after it was read above.
            if (IsTerminal(await db.WorkspaceRuns.AsNoTracking().Where(r => r.Id == id).Select(r => r.Status).FirstAsync(ct)))
                return Ok(new { message = "Run already finished." });

            run.Status = WorkspaceRunStatus.Cancelled;
            run.Error = "Cancelled.";
            run.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);

            // Ask again: the worker may have started it a moment ago, before the new status was saved.
            if (!registry.Cancel(id))
            {
                registry.Publish(id, new WorkspaceEvent("state", new { status = "Cancelled", error = "Cancelled." }));
                registry.Publish(id, new WorkspaceEvent("done", new { status = "Cancelled" }));
                registry.Complete(id);
            }
        }

        return Ok(new { message = "Stopping the run." });
    });

    /* ----------------------------------------------------------------------- sse */

    [HttpGet("runs/{id:guid}/events")]
    public async Task Events(Guid id, CancellationToken ct)
    {
        var (reader, subscription) = registry.Subscribe(id);
        using (subscription)
        {
            var run = await db.WorkspaceRuns.AsNoTracking()
                .Include(r => r.Steps)
                .FirstOrDefaultAsync(r => r.Id == id, ct);

            if (run is null)
            {
                Response.StatusCode = 404;
                await Response.WriteAsJsonAsync(new { message = "Run not found." }, ct);
                return;
            }

            Response.Headers.ContentType = "text/event-stream";
            Response.Headers.CacheControl = "no-cache, no-transform";
            Response.Headers["X-Accel-Buffering"] = "no";
            HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();

            // The stream was opened before the steps were read, so nothing is missed in between.
            // A step that is in both is sent only once.
            var lastStep = run.Steps.Count == 0 ? -1 : run.Steps.Max(s => s.Index);

            await WriteEventAsync(new WorkspaceEvent("snapshot", new
            {
                run = ToDto(run),
                steps = run.Steps.OrderBy(s => s.Index).Select(ToStepDto)
            }), ct);

            if (IsTerminal(run.Status))
            {
                await WriteEventAsync(new WorkspaceEvent("done", new
                {
                    status = run.Status.ToString(),
                    error = run.Error
                }), ct);
                return;
            }

            try
            {
                while (!ct.IsCancellationRequested)
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(20));

                    WorkspaceEvent ev;
                    try
                    {
                        ev = await reader.ReadAsync(timeout.Token);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        await Response.WriteAsync(": ping\n\n", ct);
                        await Response.Body.FlushAsync(ct);
                        continue;
                    }

                    if (ev.StepIndex is not int index || index > lastStep)
                        await WriteEventAsync(ev, ct);
                }
            }
            catch (OperationCanceledException)
            {
                // Client disconnected.
            }
            catch (ChannelClosedException)
            {
                // Run completed and the registry closed the stream.
            }
        }
    }

    /* -------------------------------------------------------------------- helpers */

    private Guid? UserId
        => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private string ProjectOf(string relativePath, string? projectPath = null)
    {
        if (!string.IsNullOrWhiteSpace(projectPath))
        {
            var project = files.NormalizeProject(projectPath);
            if (!relativePath.Equals(project, StringComparison.OrdinalIgnoreCase)
                && !relativePath.StartsWith(project + "/", StringComparison.OrdinalIgnoreCase))
            {
                throw new WorkspaceException(400, "The file path does not belong to the selected project.");
            }
            return project;
        }

        var separator = relativePath.IndexOf('/');
        return separator < 0 ? relativePath : relativePath[..separator];
    }

    private static bool IsTerminal(WorkspaceRunStatus status)
        => status is WorkspaceRunStatus.Completed or WorkspaceRunStatus.Failed or WorkspaceRunStatus.Cancelled;

    private static object ToDto(WorkspaceRun run) => new
    {
        id = run.Id,
        projectPath = run.ProjectPath,
        prompt = run.Prompt,
        mode = run.Mode == WorkspaceRunMode.Build ? "build" : "chat",
        status = run.Status.ToString(),
        plan = ParsePlan(run.PlanJson),
        modelSlug = run.ModelSlug,
        error = run.Error,
        promptTokens = run.PromptTokens,
        completionTokens = run.CompletionTokens,
        createdAt = run.CreatedAt,
        startedAt = run.StartedAt,
        completedAt = run.CompletedAt
    };

    private static object ToStepDto(WorkspaceStep step) => new
    {
        id = step.Id,
        index = step.Index,
        kind = step.Kind.ToString().ToLowerInvariant(),
        path = step.Path,
        summary = step.Summary,
        detail = step.Detail,
        createdAt = step.CreatedAt
    };

    private static List<WorkspacePlanItem>? ParsePlan(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            return JsonSerializer.Deserialize<List<WorkspacePlanItem>>(json, EventJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task WriteEventAsync(WorkspaceEvent ev, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(ev, EventJson);
        await Response.WriteAsync($"data: {json}\n\n", ct);
        await Response.Body.FlushAsync(ct);
    }

    private IActionResult Guard(Func<IActionResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (ex is WorkspaceException or IOException or UnauthorizedAccessException)
        {
            return Failure(ex);
        }
    }

    private async Task<IActionResult> GuardAsync(Func<Task<IActionResult>> action)
    {
        try
        {
            return await action();
        }
        catch (Exception ex) when (ex is WorkspaceException or IOException or UnauthorizedAccessException)
        {
            return Failure(ex);
        }
        catch (DbUpdateException)
        {
            return StatusCode(500, new { message = "The change could not be saved in the database, so nothing was changed." });
        }
    }

    private ObjectResult Failure(Exception ex)
    {
        var (status, message) = paths.Describe(ex);
        return StatusCode(status, new { message });
    }
}
