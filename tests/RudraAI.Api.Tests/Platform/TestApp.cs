using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RudraAI.Api.Auth;
using RudraAI.Api.Infrastructure;

namespace RudraAI.Api.Tests.Platform;

/// <summary>
/// The API's real middleware order, driven in memory: no socket and no database. The endpoints are
/// small stand-ins, and the API key lookup is replaced because it needs a database row.
/// </summary>
internal sealed class TestApp : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly InMemoryServer _server = new();

    public FakeTime Time { get; } = new();

    private TestApp(Action<WebApplicationBuilder>? configure)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production",
            ApplicationName = typeof(TestApp).Assembly.GetName().Name
        });
        builder.Logging.ClearProviders();
        builder.WebHost.UseServer(_server);

        builder.Services.AddMemoryCache();
        builder.Services.AddSingleton<TimeProvider>(Time);
        builder.Services.AddSingleton<WindowCounter>();
        builder.Services.AddCors(options => options.AddPolicy(RequestPipeline.WebCors, _ => { }));
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie()
            .AddScheme<AuthenticationSchemeOptions, TestApiKeyHandler>("ApiKey", _ => { });
        builder.Services.AddAuthorization(options => options.AddPolicy("ApiOrAdmin", policy => policy
            .AddAuthenticationSchemes("ApiKey")
            .RequireAuthenticatedUser()));
        builder.Services.AddControllers()
            .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = ApiErrors.InvalidModel)
            .AddApplicationPart(typeof(TestApp).Assembly);
        configure?.Invoke(builder);

        _app = builder.Build();
        _app.UseRudraPipeline();
        _app.MapControllers();
        _app.MapGet("/v1/ping", () => "pong").RequireAuthorization("ApiOrAdmin");
        _app.MapGet("/v1/crash", string () => throw new InvalidOperationException("secret detail"));
        _app.MapGet("/api/crash", string () => throw new InvalidOperationException("secret detail"));
        _app.MapGet("/api/too-large", string () => throw new BadHttpRequestException("secret detail", 413));
        _app.MapGet("/api/address", (HttpContext context) =>
            $"{context.Request.Scheme} {context.Connection.RemoteIpAddress}");
    }

    public static async Task<TestApp> StartAsync(Action<WebApplicationBuilder>? configure = null)
    {
        var app = new TestApp(configure);
        await app._app.StartAsync();
        return app;
    }

    public async Task<Reply> SendAsync(string method, string path, string? json = null, string from = "172.18.0.4",
        params (string Name, string Value)[] headers)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.Scheme = "http";
        context.Connection.RemoteIpAddress = IPAddress.Parse(from);
        foreach (var (name, value) in headers)
            context.Request.Headers[name] = value;
        if (json is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            context.Request.Body = new MemoryStream(bytes);
            context.Request.ContentType = "application/json";
            context.Request.ContentLength = bytes.Length;
            context.Features.Set<IHttpRequestBodyDetectionFeature>(new HasBody());
        }

        using var body = new MemoryStream();
        context.Response.Body = body;
        await _server.ProcessAsync(context.Features);
        return new Reply(context.Response.StatusCode, Encoding.UTF8.GetString(body.ToArray()), context.Response.Headers);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();

    private sealed class HasBody : IHttpRequestBodyDetectionFeature
    {
        public bool CanHaveBody => true;
    }

    private sealed class InMemoryServer : IServer
    {
        private Func<IFeatureCollection, Task>? _process;

        public IFeatureCollection Features { get; } = new FeatureCollection();

        public Task ProcessAsync(IFeatureCollection request) => _process!(request);

        public Task StartAsync<TContext>(IHttpApplication<TContext> application, CancellationToken ct)
            where TContext : notnull
        {
            _process = async features =>
            {
                var context = application.CreateContext(features);
                await application.ProcessRequestAsync(context);
                application.DisposeContext(context, null);
            };
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;

        public void Dispose() { }
    }

    /// <summary>Same claims as ApiKeyAuthenticationHandler: `Bearer {id}:{limit}`.</summary>
    private sealed class TestApiKeyHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var parts = Request.Headers.Authorization.ToString().Replace("Bearer ", "").Split(':');
            if (parts.Length != 2)
                return Task.FromResult(AuthenticateResult.NoResult());

            var identity = new ClaimsIdentity(
                [new Claim("api_key_id", parts[0]), new Claim("rate_limit", parts[1])], Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}

internal sealed record Reply(int Status, string Body, IHeaderDictionary Headers)
{
    public JsonElement Json => JsonDocument.Parse(Body).RootElement;
}

internal sealed class FakeTime : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 20, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

public sealed record EchoRequest(int Count, string Name);

[ApiController]
public class EchoController : ControllerBase
{
    [HttpPost("/v1/echo")]
    [HttpPost("/api/echo")]
    public IActionResult Echo([FromBody] EchoRequest request) => Ok(request);
}
