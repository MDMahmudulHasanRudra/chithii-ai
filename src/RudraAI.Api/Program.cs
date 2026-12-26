using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RudraAI.Api.Auth;
using RudraAI.Api.Data;
using RudraAI.Api.Infrastructure;
using RudraAI.Api.Options;
using RudraAI.Api.Services;

var builder = WebApplication.CreateBuilder(args);

// Local secrets live in the repo root .env (git-ignored). Inside Docker the
// connection string arrives as a real environment variable, so the file is skipped.
if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ConnectionStrings__Default")))
{
    builder.Configuration.AddInMemoryCollection(
        EnvFile.Load(Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", ".env"))));
}

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException(
        "ConnectionStrings:Default is not configured. Set ConnectionStrings__Default (env var or repo root .env).");

builder.Services.AddDbContext<RudraDbContext>(options => options.UseNpgsql(connectionString));

builder.Services.AddOptions<InferenceOptions>()
    .Bind(builder.Configuration.GetSection("Inference"))
    .PostConfigure(options =>
    {
        if (Directory.Exists(options.ModelsDirectory))
            return;

        var fallback = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", "models"));
        if (Directory.Exists(fallback))
            options.ModelsDirectory = fallback;
    });

builder.Services.AddOptions<WorkspaceOptions>()
    .Bind(builder.Configuration.GetSection("Workspace"))
    .PostConfigure(options =>
    {
        // Running `dotnet run` outside Docker: use the repo-local workspace folder instead
        // of the container mount path.
        if (Directory.Exists(options.Root))
            return;

        var fallback = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", "workspace"));
        options.Root = fallback;
        options.DisplayRoot = fallback;
    });

builder.Services.AddHttpClient("llama", (sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<InferenceOptions>>().Value;
    client.BaseAddress = new Uri(options.BaseUrl);
    client.Timeout = TimeSpan.FromMinutes(15);
});

builder.Services.AddSingleton<LlamaClient>(sp =>
    new LlamaClient(sp.GetRequiredService<IHttpClientFactory>().CreateClient("llama")));
builder.Services.AddSingleton<LlamaServerManager>();

// Model downloads take minutes, so the reader sets its own time limits.
builder.Services.AddHttpClient(HuggingFaceHub.ClientName, client =>
{
    client.BaseAddress = new Uri("https://huggingface.co/");
    client.Timeout = Timeout.InfiniteTimeSpan;
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(15) });
builder.Services.AddSingleton<HuggingFaceHub>();
builder.Services.AddSingleton<ModelDownloader>();
builder.Services.AddScoped<ModelRegistryService>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddScoped<KnowledgeService>();
builder.Services.AddScoped<UsageLogger>();
builder.Services.AddSingleton<WorkspacePathResolver>();
builder.Services.AddScoped<WorkspaceFileService>();
builder.Services.AddScoped<WorkspacePromptBuilder>();
builder.Services.AddScoped<WorkspaceAgentService>();
builder.Services.AddSingleton<WorkspaceRunRegistry>();
builder.Services.AddSingleton<WorkspaceRunQueue>();
builder.Services.AddHostedService<WorkspaceRunWorker>();
builder.Services.AddHostedService<InferenceBootstrapService>();
builder.Services.AddMemoryCache();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<WindowCounter>();
builder.Services.AddSingleton<LoginGuard>();

// Streams stay open for minutes; do not let them use up the container's whole stop grace period.
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(10));

// Docker sets this to a volume, so a rebuilt container still accepts existing sign-ins.
// Without it (`dotnet run`) ASP.NET Core keeps the keys in the user profile.
if (builder.Configuration["DataProtection:KeysDirectory"] is { Length: > 0 } keysDirectory)
{
    builder.Services.AddDataProtection()
        .SetApplicationName("RudraAI")
        .PersistKeysToFileSystem(Directory.CreateDirectory(keysDirectory));
}

if (builder.Configuration.GetValue("Proxy:TrustForwardedHeaders", false))
    builder.Services.Configure<ForwardedHeadersOptions>(RequestPipeline.TrustForwardedHeaders);

builder.Services.AddControllers()
    .ConfigureApiBehaviorOptions(options => options.InvalidModelStateResponseFactory = ApiErrors.InvalidModel);
builder.Services.AddOpenApi();

builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(CookieAuthenticationDefaults.AuthenticationScheme, options =>
    {
        options.Cookie.Name = "rudra_auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        // Auth__SecureCookie=true once the app is served over HTTPS.
        options.Cookie.SecurePolicy = builder.Configuration.GetValue("Auth:SecureCookie", false) ? CookieSecurePolicy.Always : CookieSecurePolicy.None;
        options.ExpireTimeSpan = TimeSpan.FromDays(7);
        options.SlidingExpiration = true;
        options.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = ConsoleSession.ValidateAsync,
            OnRedirectToLogin = context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            },
            OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }
        };
    })
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>("ApiKey", _ => { });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("ApiOrAdmin", policy => policy
        .AddAuthenticationSchemes("ApiKey", CookieAuthenticationDefaults.AuthenticationScheme)
        .RequireAuthenticatedUser());

    // Filesystem access is cookie-only on purpose: API keys must never reach the workspace.
    options.AddPolicy("WorkspaceAdmin", policy => policy
        .AddAuthenticationSchemes(CookieAuthenticationDefaults.AuthenticationScheme)
        .RequireAuthenticatedUser()
        .RequireRole("Admin"));
});

builder.Services.AddCors(options => options.AddPolicy(RequestPipeline.WebCors, policy => policy
    .WithOrigins(RequestPipeline.CorsOrigins(builder.Configuration["Cors:Origins"]))
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()));

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<RudraDbContext>();
    await DbSeeder.MigrateWithRetryAsync(db, app.Logger, CancellationToken.None);
    await DbSeeder.SeedAsync(scope.ServiceProvider, CancellationToken.None);
    app.Logger.LogInformation("Database ready ({Models} models registered)",
        await db.Models.CountAsync());
}

if (app.Environment.IsDevelopment())
    app.MapOpenApi();

app.UseRudraPipeline();
app.MapControllers();

app.Run();
