using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;

namespace RudraAI.Api.Services;

public static class DbSeeder
{
    public const string DefaultUsername = "admin";
    public const string DefaultPassword = "admin";

    public static async Task SeedAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<RudraDbContext>();

        if (!await db.Users.AnyAsync(ct))
        {
            db.Users.Add(new User
            {
                Username = DefaultUsername,
                PasswordHash = PasswordHasher.Hash(DefaultPassword),
                Role = UserRole.Admin,
                IsActive = true
            });
            await db.SaveChangesAsync(ct);
        }

        await services.GetRequiredService<ModelRegistryService>().ScanAsync(ct);
    }

    /// <summary>Waits for PostgreSQL to accept connections (containers start in parallel).</summary>
    public static async Task MigrateWithRetryAsync(RudraDbContext db, ILogger logger, CancellationToken ct)
    {
        for (var attempt = 1; attempt <= 15; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(ct);
                return;
            }
            catch (Exception ex) when (attempt < 15)
            {
                logger.LogWarning("Database not ready (attempt {Attempt}): {Message}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }

        await db.Database.MigrateAsync(ct);
    }
}
