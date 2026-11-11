using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Options;

namespace RudraAI.Api.Services;

/// <summary>Loads the most recently used enabled model in the background on startup.</summary>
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
            var model = await db.Models
                .Where(m => m.IsEnabled)
                .OrderByDescending(m => m.LastLoadedAt ?? DateTimeOffset.MinValue)
                .ThenBy(m => m.SizeBytes)
                .FirstOrDefaultAsync(stoppingToken);

            if (model is null || manager.Status.Running)
                return;

            await manager.LoadAsync(model, stoppingToken);
            logger.LogInformation("Auto-loaded model {Model}", model.DisplayName);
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
}
