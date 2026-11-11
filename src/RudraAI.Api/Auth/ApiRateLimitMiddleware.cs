using Microsoft.Extensions.Caching.Memory;

namespace RudraAI.Api.Auth;

/// <summary>Fixed-window per-minute limit for /v1 traffic, driven by the API key's rate_limit claim.</summary>
public sealed class ApiRateLimitMiddleware(RequestDelegate next, IMemoryCache cache)
{
    private sealed class Counter
    {
        public int Count;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/v1"))
        {
            await next(context);
            return;
        }

        var limitClaim = context.User.FindFirst("rate_limit")?.Value;
        if (!int.TryParse(limitClaim, out var limit) || limit <= 0)
        {
            await next(context);
            return;
        }

        var keyId = context.User.FindFirst("api_key_id")?.Value ?? "anonymous";
        var window = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 60;
        var counter = cache.GetOrCreate($"rate:{keyId}:{window}", entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(70);
            return new Counter();
        })!;

        if (Interlocked.Increment(ref counter.Count) > limit)
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = "60";
            await context.Response.WriteAsJsonAsync(new
            {
                error = new { message = "Rate limit exceeded.", type = "rate_limit_error" }
            });
            return;
        }

        await next(context);
    }
}
