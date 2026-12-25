using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RudraAI.Api.Services;

namespace RudraAI.Api.Controllers;

public sealed record UpdateSettingsRequest(
    int ContextSize,
    int GpuLayers,
    int Threads,
    double Temperature,
    int MaxTokens,
    bool EnableThinking,
    string SystemPrompt,
    string? ResponseLanguage);

[ApiController]
[Route("api/settings")]
[Authorize]
public class SettingsController(SettingsService settings) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await settings.GetAsync(ct));

    [HttpPut]
    public async Task<IActionResult> Update([FromBody] UpdateSettingsRequest request, CancellationToken ct)
    {
        if (request.ContextSize is < 256 or > 131072)
            return BadRequest(new { message = "Context size must be between 256 and 131072." });

        if (request.Temperature is < 0 or > 2)
            return BadRequest(new { message = "Temperature must be between 0 and 2." });

        if (request.MaxTokens is < 1 or > 32768)
            return BadRequest(new { message = "Max tokens must be between 1 and 32768." });

        var updated = await settings.UpdateAsync(new AppSettings(
            request.ContextSize,
            request.GpuLayers,
            request.Threads,
            request.Temperature,
            request.MaxTokens,
            request.EnableThinking,
            request.SystemPrompt,
            request.ResponseLanguage ?? AppSettings.EnglishFirst), ct);

        return Ok(updated);
    }
}
