using Microsoft.AspNetCore.HttpOverrides;
using RudraAI.Api.Auth;

namespace RudraAI.Api.Infrastructure;

/// <summary>Middleware order of the API. Kept apart from Program so tests run the real order.</summary>
internal static class RequestPipeline
{
    public const string WebCors = "rudra-web";

    public static void UseRudraPipeline(this WebApplication app)
    {
        // Does nothing unless TrustForwardedHeaders switched it on.
        app.UseForwardedHeaders();
        app.UseApiErrors();
        app.UseCors(WebCors);
        app.UseAuthentication();
        app.UseAuthorization();
        app.UseMiddleware<ApiRateLimitMiddleware>();
    }

    /// <summary>
    /// Takes the client address and scheme from the nearest reverse proxy, which must be on this
    /// machine or a private network. Only for setups with such a proxy: the bundled frontend passes
    /// these headers through unchanged, so without one a visitor could write any address there.
    /// </summary>
    public static void TrustForwardedHeaders(ForwardedHeadersOptions options)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        foreach (var network in (string[])["127.0.0.0/8", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"])
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }

    /// <summary>Comma-separated browser origins that may call the API directly.</summary>
    public static string[] CorsOrigins(string? configured)
    {
        var origins = (configured ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(origin => origin.TrimEnd('/'))
            .ToArray();

        return origins.Length > 0 ? origins : ["http://localhost:3000"];
    }
}
