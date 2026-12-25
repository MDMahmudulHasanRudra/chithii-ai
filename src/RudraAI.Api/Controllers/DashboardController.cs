using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Services;

namespace RudraAI.Api.Controllers;

[ApiController]
[Route("api")]
[Authorize]
public class DashboardController(
    RudraDbContext db,
    LlamaServerManager manager,
    SettingsService settingsService) : ControllerBase
{
    [HttpGet("dashboard")]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var status = manager.Status;

        var requests = await db.UsageLogs.CountAsync(ct);
        var promptTokens = await db.UsageLogs.SumAsync(u => (long?)u.PromptTokens, ct) ?? 0;
        var completionTokens = await db.UsageLogs.SumAsync(u => (long?)u.CompletionTokens, ct) ?? 0;
        var sessions = await db.ChatSessions.CountAsync(ct);
        var messages = await db.ChatMessages.CountAsync(ct);
        var modelCount = await db.Models.CountAsync(ct);
        var apiKeyCount = await db.ApiKeys.CountAsync(k => k.IsActive, ct);

        var recent = await db.UsageLogs.AsNoTracking()
            .OrderByDescending(u => u.CreatedAt)
            .Take(8)
            .Select(u => new
            {
                u.Id,
                u.Endpoint,
                u.StatusCode,
                u.PromptTokens,
                u.CompletionTokens,
                u.DurationMs,
                u.CreatedAt
            })
            .ToListAsync(ct);

        var settings = await settingsService.GetAsync(ct);

        return Ok(new
        {
            inference = status,
            models = new { total = modelCount, loaded = status.ModelSlug },
            apiKeys = new { active = apiKeyCount },
            totals = new { requests, promptTokens, completionTokens, tokens = promptTokens + completionTokens, sessions, messages },
            settings,
            system = SystemMetricsReader.Read(),
            recent
        });
    }

    [HttpGet("usage")]
    public async Task<IActionResult> Usage([FromQuery] int take = 100, CancellationToken ct = default)
    {
        take = Math.Clamp(take, 1, 500);

        var logs = await db.UsageLogs.AsNoTracking()
            .OrderByDescending(u => u.CreatedAt)
            .Take(take)
            .Select(u => new
            {
                u.Id,
                u.Endpoint,
                u.StatusCode,
                u.PromptTokens,
                u.CompletionTokens,
                u.TotalTokens,
                u.DurationMs,
                u.CreatedAt,
                KeyName = u.ApiKey != null ? u.ApiKey.Name : null
            })
            .ToListAsync(ct);

        return Ok(logs);
    }

    [HttpDelete("usage")]
    [Authorize(Roles = nameof(UserRole.Admin))]
    public async Task<IActionResult> ClearUsage(CancellationToken ct)
    {
        var count = await db.UsageLogs.ExecuteDeleteAsync(ct);
        return Ok(new { message = $"Deleted {count} log entries." });
    }
}
