using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

/// <summary>
/// Loads a model in the background on startup: the one used last, or the smallest one on the
/// first start. When a load fails it tries the others, smallest first.
/// </summary>
public sealed class InferenceBootstrapService(
    IServiceScopeFactory scopes,
    LlamaServerManager manager,
    IOptions<InferenceOptions> options,
    ILogger<InferenceBootstrapService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.AutoLoad)
            return;

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);

            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<RudraDbContext>();
            var candidates = Candidates(await db.Models.ToListAsync(stoppingToken), File.Exists);
            if (candidates.Count == 0)
                logger.LogInformation("Auto-load skipped: no model file was found.");

            foreach (var model in candidates)
            {
                try
                {
                    var status = await manager.LoadAsync(model, stoppingToken, onlyIfIdle: true);
                    if (status.ModelId != model.Id)
                        return; // someone loaded another model in the meantime
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Auto-load of {Model} failed", model.DisplayName);
                    continue;
                }

                model.LastLoadedAt = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(CancellationToken.None);
                logger.LogInformation("Auto-loaded model {Model}", model.DisplayName);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // shutting down
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Auto-load skipped; load a model from the Models page.");
        }
    }

    internal static IReadOnlyList<ModelRecord> Candidates(IEnumerable<ModelRecord> models, Func<string, bool> fileExists)
    {
        var usable = models.Where(m => m.IsEnabled && fileExists(m.FilePath)).OrderBy(m => m.SizeBytes).ToList();
        var lastUsed = usable.Where(m => m.LastLoadedAt is not null).MaxBy(m => m.LastLoadedAt);
        return lastUsed is null ? usable : [lastUsed, .. usable.Where(m => m != lastUsed)];
    }
}
