using RudraAI.Api.Infrastructure;

namespace RudraAI.Api.Auth;

/// <summary>
/// Fixed-window per-minute limit for /v1 traffic, driven by the API key's rate_limit claim.
/// Must run after UseAuthorization: the "ApiKey" scheme only authenticates there.
/// </summary>
public sealed class ApiRateLimitMiddleware(RequestDelegate next, WindowCounter counter)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var limitClaim = context.User.FindFirst("rate_limit")?.Value;
        if (!context.Request.Path.StartsWithSegments("/v1")
            || !int.TryParse(limitClaim, out var limit)
            || limit <= 0)
        {
            await next(context);
            return;
        }

        var keyId = context.User.FindFirst("api_key_id")?.Value ?? "anonymous";
        if (counter.Hit($"rate:{keyId}", limit, TimeSpan.FromMinutes(1)) is { } wait)
        {
            var seconds = WindowCounter.Seconds(wait);
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = seconds.ToString();
            await ApiErrors.WriteAsync(context, $"Rate limit exceeded. Try again in {seconds} s.");
            return;
        }

        await next(context);
    }
}
