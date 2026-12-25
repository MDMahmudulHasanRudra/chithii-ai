using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;

namespace RudraAI.Api.Services;

/// <summary>Drains <see cref="WorkspaceRunQueue"/> and executes one run per work item.</summary>
public sealed class WorkspaceRunWorker(
    WorkspaceRunQueue queue,
    WorkspaceRunRegistry registry,
    IServiceScopeFactory scopes,
    ILogger<WorkspaceRunWorker> logger) : BackgroundService
{
    // Requests are served while the sweep below runs, so it must leave newer runs alone.
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await MarkInterruptedRunsAsync(stoppingToken);

        await foreach (var runId in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                // Everything is inside the try: one database error here would otherwise stop the whole API.
                if (!await IsStillQueuedAsync(runId))
                {
                    registry.Publish(runId, new WorkspaceEvent("done", new { status = "Cancelled" }));
                    continue;
                }

                var token = registry.Begin(runId, stoppingToken);
                using var scope = scopes.CreateScope();
                var agent = scope.ServiceProvider.GetRequiredService<WorkspaceAgentService>();
                await agent.RunAsync(runId, token);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                await EndAsync(runId, WorkspaceRunStatus.Failed, "Interrupted because the API stopped.");
            }
            catch (OperationCanceledException) when (registry.IsCancelled(runId))
            {
                // Stopped before the agent took over; later it records this itself.
                await EndAsync(runId, WorkspaceRunStatus.Cancelled, "Cancelled.");
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Workspace run {RunId} crashed", runId);
                await EndAsync(runId, WorkspaceRunStatus.Failed, "The run failed. See the API log for details.");
            }
            finally
            {
                registry.Complete(runId);
            }
        }
    }

    private async Task<bool> IsStillQueuedAsync(Guid runId)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<RudraDbContext>();
        var status = await db.WorkspaceRuns
            .Where(r => r.Id == runId)
            .Select(r => (WorkspaceRunStatus?)r.Status)
            .FirstOrDefaultAsync();
        return status == WorkspaceRunStatus.Queued;
    }

    private async Task MarkInterruptedRunsAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<RudraDbContext>();
            var stale = await db.WorkspaceRuns
                .Where(r => r.CreatedAt < _startedAt
                            && (r.Status == WorkspaceRunStatus.Queued
                                || r.Status == WorkspaceRunStatus.Planning
                                || r.Status == WorkspaceRunStatus.AwaitingPlanApproval
                                || r.Status == WorkspaceRunStatus.Running))
                .ToListAsync(ct);

            foreach (var run in stale)
            {
                run.Status = WorkspaceRunStatus.Failed;
                run.Error = "Interrupted by an API restart.";
                run.CompletedAt = DateTimeOffset.UtcNow;
            }

            if (stale.Count > 0)
            {
                await db.SaveChangesAsync(ct);
                logger.LogInformation("Marked {Count} interrupted workspace runs as failed", stale.Count);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not sweep interrupted workspace runs");
        }
    }

    private async Task EndAsync(Guid runId, WorkspaceRunStatus status, string message)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<RudraDbContext>();
            var run = await db.WorkspaceRuns.FirstOrDefaultAsync(r => r.Id == runId);
            if (run is null)
                return;

            run.Status = status;
            run.Error = message;
            run.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            registry.Publish(runId, new WorkspaceEvent("state", new { status = status.ToString(), error = message }));
            registry.Publish(runId, new WorkspaceEvent("done", new { status = status.ToString(), error = message }));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not record the end of workspace run {RunId}", runId);
        }
    }
}
