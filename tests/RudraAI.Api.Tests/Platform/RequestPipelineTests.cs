using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using RudraAI.Api.Infrastructure;

namespace RudraAI.Api.Tests.Platform;

public class RequestPipelineTests
{
    [Fact]
    public async Task An_api_key_is_stopped_at_its_limit_until_the_minute_is_over()
    {
        await using var app = await TestApp.StartAsync();
        Task<Reply> Ping(string key) => app.SendAsync("GET", "/v1/ping", headers: ("Authorization", $"Bearer {key}"));

        Assert.Equal(200, (await Ping("a:2")).Status);
        Assert.Equal(200, (await Ping("a:2")).Status);

        app.Time.Now += TimeSpan.FromSeconds(18);
        var blocked = await Ping("a:2");
        Assert.Equal(429, blocked.Status);
        Assert.Equal("42", blocked.Headers.RetryAfter.ToString());
        Assert.Equal("rate_limit_error", blocked.Json.GetProperty("error").GetProperty("type").GetString());

        // Other keys, and keys without a limit, are not affected.
        Assert.Equal(200, (await Ping("b:2")).Status);
        for (var i = 0; i < 5; i++)
            Assert.Equal(200, (await Ping("c:0")).Status);

        app.Time.Now += TimeSpan.FromSeconds(42);
        Assert.Equal(200, (await Ping("a:2")).Status);
    }

    [Fact]
    public async Task Unhandled_errors_return_json_without_details()
    {
        await using var app = await TestApp.StartAsync();

        var api = await app.SendAsync("GET", "/api/crash");
        Assert.Equal(500, api.Status);
        Assert.NotEmpty(api.Json.GetProperty("message").GetString()!);
        Assert.DoesNotContain("secret detail", api.Body);

        var v1 = await app.SendAsync("GET", "/v1/crash");
        Assert.Equal(500, v1.Status);
        Assert.Equal("server_error", v1.Json.GetProperty("error").GetProperty("type").GetString());
        Assert.DoesNotContain("secret detail", v1.Body);

        Assert.Equal(413, (await app.SendAsync("GET", "/api/too-large")).Status);
    }

    [Fact]
    public async Task Refused_requests_say_why()
    {
        await using var app = await TestApp.StartAsync();

        var noKey = await app.SendAsync("GET", "/v1/ping");
        Assert.Equal(401, noKey.Status);
        Assert.Equal("Missing or invalid API key.",
            noKey.Json.GetProperty("error").GetProperty("message").GetString());

        var missing = await app.SendAsync("POST", "/api/echo", """{"count":1}""");
        Assert.Equal(400, missing.Status);
        Assert.Equal("Missing or not valid: Name.", missing.Json.GetProperty("message").GetString());
        Assert.True(missing.Json.TryGetProperty("errors", out _));

        var badType = await app.SendAsync("POST", "/v1/echo", """{"count":"many","name":"a"}""");
        Assert.Equal(400, badType.Status);
        Assert.Equal("Missing or not valid: count.",
            badType.Json.GetProperty("error").GetProperty("message").GetString());
    }

    [Fact]
    public async Task Forwarded_headers_count_only_when_a_private_proxy_is_trusted()
    {
        (string, string)[] headers = [("X-Forwarded-For", "6.6.6.6, 203.0.113.9"), ("X-Forwarded-Proto", "https")];

        await using var direct = await TestApp.StartAsync();
        Assert.Equal("http 172.18.0.4", (await direct.SendAsync("GET", "/api/address", headers: headers)).Body);

        await using var proxied = await TestApp.StartAsync(builder =>
            builder.Services.Configure<ForwardedHeadersOptions>(RequestPipeline.TrustForwardedHeaders));
        Assert.Equal("https 203.0.113.9", (await proxied.SendAsync("GET", "/api/address", headers: headers)).Body);
        Assert.Equal("http 198.51.100.7",
            (await proxied.SendAsync("GET", "/api/address", from: "198.51.100.7", headers: headers)).Body);
    }

    [Fact]
    public void Cors_origins_come_from_configuration_with_the_local_console_as_default()
    {
        Assert.Equal(["http://localhost:3000"], RequestPipeline.CorsOrigins(null));
        Assert.Equal(["http://localhost:3000"], RequestPipeline.CorsOrigins(" "));
        Assert.Equal(["https://a.example", "https://b.example"],
            RequestPipeline.CorsOrigins("https://a.example/, https://b.example"));
    }
}
