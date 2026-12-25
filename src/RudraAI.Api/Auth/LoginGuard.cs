using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace RudraAI.Api.Auth;

/// <summary>
/// Slows down password guessing: a fixed number of failed sign-ins per user name and address.
/// Behind the bundled frontend every visitor can share one address, so a browser that signed in
/// before carries a protected cookie and is counted on its own. Somebody else's failures
/// therefore never lock out the real admin on a known browser.
/// </summary>
public sealed class LoginGuard(WindowCounter counter, IDataProtectionProvider protection, IConfiguration configuration)
{
    public const int MaxFailures = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);

    internal const string DeviceCookie = "rudra_device";
    private const int MaxNameLength = 64;

    private readonly IDataProtector _protector = protection.CreateProtector("RudraAI.LoginDevice");

    /// <summary>
    /// Counts the attempt before the password is checked, so parallel guesses cannot slip past.
    /// Returns the time to wait, or null when the attempt may go ahead.
    /// </summary>
    public TimeSpan? Begin(HttpContext context, string username) =>
        counter.Hit(Key(context, username), MaxFailures, Window);

    /// <summary>Clears the count after a successful sign-in and remembers this browser.</summary>
    public void Succeeded(HttpContext context, string username)
    {
        counter.Reset(Key(context, username));

        if (DeviceId(context, username) is not null)
            return;

        context.Response.Cookies.Append(
            DeviceCookie,
            _protector.Protect($"{Guid.NewGuid():n}|{Normalize(username)}"),
            new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = configuration.GetValue("Auth:SecureCookie", false),
                Path = "/api/auth",
                MaxAge = TimeSpan.FromDays(365)
            });
    }

    private string Key(HttpContext context, string username) =>
        $"login:{DeviceId(context, username) ?? Address(context.Connection.RemoteIpAddress)}:{Normalize(username)}";

    private string? DeviceId(HttpContext context, string username)
    {
        if (context.Request.Cookies[DeviceCookie] is not { Length: > 0 } cookie)
            return null;

        try
        {
            var parts = _protector.Unprotect(cookie).Split('|', 2);
            return parts.Length == 2 && parts[1] == Normalize(username) ? parts[0] : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private static string Normalize(string username) =>
        (username.Length > MaxNameLength ? username[..MaxNameLength] : username).ToLowerInvariant();

    /// <summary>One IPv6 visitor owns a whole /64, so only that part counts.</summary>
    internal static string Address(IPAddress? address)
    {
        if (address is null)
            return "unknown";
        if (address.IsIPv4MappedToIPv6)
            return address.MapToIPv4().ToString();
        return address.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8))
            : address.ToString();
    }
}
