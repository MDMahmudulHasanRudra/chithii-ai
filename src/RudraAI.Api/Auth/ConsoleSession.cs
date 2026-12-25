using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;

namespace RudraAI.Api.Auth;

/// <summary>
/// Claims of the console cookie. The stamp is derived from the password hash, so changing the
/// password ends every other session without a database column.
/// </summary>
public static class ConsoleSession
{
    private const string StampClaim = "session_stamp";

    public static ClaimsPrincipal CreatePrincipal(User user) =>
        new(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.Role, user.Role.ToString()),
            new Claim(StampClaim, Stamp(user))
        ], CookieAuthenticationDefaults.AuthenticationScheme));

    /// <summary>False once the user is gone, disabled, has another role or another password.</summary>
    internal static bool IsCurrent(ClaimsPrincipal? principal, User? user) =>
        user is { IsActive: true }
        && principal?.FindFirstValue(StampClaim) == Stamp(user)
        && principal.IsInRole(user.Role.ToString());

    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var user = Guid.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
            ? await context.HttpContext.RequestServices.GetRequiredService<RudraDbContext>().Users.AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == id, context.HttpContext.RequestAborted)
            : null;

        if (!IsCurrent(context.Principal, user))
            context.RejectPrincipal();
    }

    private static string Stamp(User user) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user.PasswordHash)))[..16];
}
