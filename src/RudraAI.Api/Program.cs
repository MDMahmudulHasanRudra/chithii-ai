using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// Local secrets live in the repo root .env (git-ignored) and are shared with Docker.
builder.Configuration.AddInMemoryCollection(
    EnvFile.Load(Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "..", ".env"))));

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException(
        "ConnectionStrings:Default is not configured. Expected ConnectionStrings__Default in the repo root .env.");

builder.Services.AddDbContext<RudraDbContext>(options => options.UseNpgsql(connectionString));

builder.Services.AddControllers();
builder.Services.AddOpenApi();

const string WebCors = "rudra-web";
builder.Services.AddCors(options => options.AddPolicy(WebCors, policy => policy
    .WithOrigins("http://localhost:3000")
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}
else
{
    app.UseHttpsRedirection();
}

app.UseCors(WebCors);
app.UseAuthorization();
app.MapControllers();

app.Run();
