using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Npgsql;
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
            if (!string.IsNullOrWhiteSpace(password) && password.Length < PasswordHasher.MinimumLength)
                throw new InvalidOperationException(
                    $"Admin__InitialPassword must be at least {PasswordHasher.MinimumLength} characters.");

            db.Users.Add(new User
            {
                Username = DefaultUsername,
                PasswordHash = PasswordHasher.Hash(string.IsNullOrWhiteSpace(password) ? DefaultPassword : password),
                Role = UserRole.Admin,
                IsActive = true
            });
            await db.SaveChangesAsync(ct);
        }

        try
        {
            await services.GetRequiredService<ModelRegistryService>().ScanAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One unreadable folder or odd file must not keep the whole console from starting.
            services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DbSeeder))
                .LogError(ex, "Could not scan the models folder. Fix it, then use Rescan on the Models page.");
        }
    }

    /// <summary>Waits for PostgreSQL to accept connections (containers start in parallel).</summary>
    public static async Task MigrateWithRetryAsync(RudraDbContext db, ILogger logger, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(ct);
                return;
            }
            catch (Exception ex) when (IsLoginRefused(ex))
            {
                throw new InvalidOperationException(
                    "PostgreSQL refused the user name or password. Check POSTGRES_USER and POSTGRES_PASSWORD in .env " +
                    "(or ConnectionStrings__Default for `dotnet run`). PostgreSQL keeps the password it was first " +
                    "started with; changing .env later does not change it in an existing database volume.", ex);
            }
            catch (Exception ex) when (attempt < 15 && IsNotReadyYet(ex))
            {
                logger.LogWarning("Database not ready (attempt {Attempt}): {Message}", attempt, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
            }
        }
    }

    internal static bool IsLoginRefused(Exception ex) =>
        Chain(ex).OfType<PostgresException>().Any(e => e.SqlState is
            PostgresErrorCodes.InvalidPassword or PostgresErrorCodes.InvalidAuthorizationSpecification);

    /// <summary>
    /// True for problems that waiting can solve: no connection yet, or an answer PostgreSQL itself
    /// calls temporary. A failing migration is neither and must surface at once.
    /// </summary>
    internal static bool IsNotReadyYet(Exception ex) =>
        Chain(ex).OfType<PostgresException>().FirstOrDefault() is { } answer
            ? answer.IsTransient
            : Chain(ex).Any(e => e is NpgsqlException or SocketException or TimeoutException);

    private static IEnumerable<Exception> Chain(Exception ex)
    {
        for (Exception? current = ex; current is not null; current = current.InnerException)
            yield return current;
    }
}
