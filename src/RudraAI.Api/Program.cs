using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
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

builder.Services.AddControllers();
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

const string WebCors = "rudra-web";
builder.Services.AddCors(options => options.AddPolicy(WebCors, policy => policy
    .WithOrigins("http://localhost:3000")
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
{
    app.MapOpenApi();
}
else
{
    app.UseHttpsRedirection();
}

app.UseCors(WebCors);
app.UseAuthentication();
app.UseMiddleware<ApiRateLimitMiddleware>();
app.UseAuthorization();

app.MapControllers();

app.Run();
