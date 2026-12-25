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
            // On a server the first password comes from the environment, so admin/admin never exists there.
            var configuration = services.GetRequiredService<IConfiguration>();
            var password = configuration["Admin:InitialPassword"];
            if (configuration.GetValue("Auth:SecureCookie", false) && string.IsNullOrWhiteSpace(password))
                throw new InvalidOperationException("Set Admin__InitialPassword before the first start on a public address.");

            db.Users.Add(new User
            {
                Username = DefaultUsername,
                PasswordHash = PasswordHasher.Hash(string.IsNullOrWhiteSpace(password) ? DefaultPassword : password),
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
