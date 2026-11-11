using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Data;
using RudraAI.Api.Services;

namespace RudraAI.Api.Auth;

/// <summary>Authenticates `Authorization: Bearer rudra_...` against the hashed API keys table.</summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    RudraDbContext db) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("Authorization", out var header))
            return AuthenticateResult.NoResult();

        var value = header.ToString();
        if (!value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();

        var raw = value["Bearer ".Length..].Trim();
        if (!raw.StartsWith(ApiKeyFactory.Prefix, StringComparison.Ordinal))
            return AuthenticateResult.Fail("Invalid API key.");

        var hash = ApiKeyFactory.Hash(raw);
        var key = await db.ApiKeys
            .FirstOrDefaultAsync(k => k.KeyHash == hash && k.IsActive && k.RevokedAt == null, Context.RequestAborted);

        if (key is null)
            return AuthenticateResult.Fail("Invalid API key.");

        key.LastUsedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(Context.RequestAborted);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, key.Id.ToString()),
            new(ClaimTypes.Name, key.Name),
            new(ClaimTypes.Role, "Api"),
            new("api_key_id", key.Id.ToString()),
            new("rate_limit", (key.RateLimitPerMinute ?? 0).ToString())
        };

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}
