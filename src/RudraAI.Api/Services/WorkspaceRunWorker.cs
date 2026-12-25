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
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await MarkInterruptedRunsAsync(stoppingToken);

        await foreach (var runId in queue.Reader.ReadAllAsync(stoppingToken))
        {
            if (registry.IsTerminal(runId))
                continue;

            if (!await IsStillQueuedAsync(runId))
            {
                registry.Publish(runId, new WorkspaceEvent("done", new { status = "Cancelled" }));
                registry.Complete(runId);
                continue;
            }

            var token = registry.Begin(runId, stoppingToken);

            try
            {
                using var scope = scopes.CreateScope();
                var agent = scope.ServiceProvider.GetRequiredService<WorkspaceAgentService>();
                await agent.RunAsync(runId, token);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                await FailAsync(runId, "Interrupted because the API stopped.");
            }
            catch (OperationCanceledException)
            {
                // The agent records its own cancellation state.
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Workspace run {RunId} crashed", runId);
                await FailAsync(runId, "The run failed: " + ex.Message);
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
                .Where(r => r.Status == WorkspaceRunStatus.Queued
                            || r.Status == WorkspaceRunStatus.Planning
                            || r.Status == WorkspaceRunStatus.AwaitingPlanApproval
                            || r.Status == WorkspaceRunStatus.Running)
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

    private async Task FailAsync(Guid runId, string message)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<RudraDbContext>();
            var run = await db.WorkspaceRuns.FirstOrDefaultAsync(r => r.Id == runId);
            if (run is null)
                return;

            run.Status = WorkspaceRunStatus.Failed;
            run.Error = message;
            run.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            registry.Publish(runId, new WorkspaceEvent("state", new { status = "Failed", error = message }));
            registry.Publish(runId, new WorkspaceEvent("done", new { status = "Failed", error = message }));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not record failure for workspace run {RunId}", runId);
        }
    }
}
