using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Entities;
using RudraAI.Api.Services;

namespace RudraAI.Api.Controllers;

public sealed record CreateApiKeyRequest(string Name, int? RateLimitPerMinute);

[ApiController]
[Route("api/apikeys")]
[Authorize(Roles = nameof(UserRole.Admin))]
public class ApiKeysController(RudraDbContext db) : ControllerBase
{
    private const int MaxNameLength = 100;

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var keys = await db.ApiKeys.AsNoTracking()
            .OrderByDescending(k => k.CreatedAt)
            .Select(k => new
            {
                k.Id,
                k.Name,
                k.KeyPrefix,
                k.RateLimitPerMinute,
                k.IsActive,
                k.CreatedAt,
                k.LastUsedAt,
                k.RevokedAt
            })
            .ToListAsync(ct);

        return Ok(keys);
    }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateApiKeyRequest request, CancellationToken ct)
    {
        if (ValidateName(request.Name) is { } problem)
            return BadRequest(new { message = problem });

        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(userIdClaim, out var userId))
            return Unauthorized();

        var plaintext = ApiKeyFactory.Create();
        var key = new ApiKey
        {
            UserId = userId,
            Name = request.Name.Trim(),
            KeyPrefix = ApiKeyFactory.DisplayPrefix(plaintext),
            KeyHash = ApiKeyFactory.Hash(plaintext),
            RateLimitPerMinute = request.RateLimitPerMinute is > 0 ? request.RateLimitPerMinute : null
        };

        db.ApiKeys.Add(key);
        await db.SaveChangesAsync(ct);

        // The plaintext key is returned exactly once.
        return Ok(new
        {
            key.Id,
            key.Name,
            key.KeyPrefix,
            key.RateLimitPerMinute,
            key.CreatedAt,
            plaintext
        });
    }

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Revoke(Guid id, CancellationToken ct)
    {
        var key = await db.ApiKeys.FirstOrDefaultAsync(k => k.Id == id, ct);
        if (key is null)
            return NotFound(new { message = "API key not found." });

        key.IsActive = false;
        key.RevokedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return Ok(new { message = "API key revoked." });
    }

    /// <summary>What is wrong with the name, or null when it can be stored.</summary>
    internal static string? ValidateName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "Name is required.";
        return name.Trim().Length > MaxNameLength ? $"Name must be at most {MaxNameLength} characters." : null;
    }
}
