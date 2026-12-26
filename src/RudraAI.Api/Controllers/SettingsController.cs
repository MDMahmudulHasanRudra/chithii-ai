using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RudraAI.Api.Entities;
using RudraAI.Api.Services;

namespace RudraAI.Api.Controllers;

public sealed record UpdateSettingsRequest(
    int ContextSize,
    int GpuLayers,
    int Threads,
    double Temperature,
    int MaxTokens,
    bool EnableThinking,
    string? SystemPrompt,
    string? ResponseLanguage);

[ApiController]
[Route("api/settings")]
[Authorize]
public class SettingsController(SettingsService settings) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct) => Ok(await settings.GetAsync(ct));

    private const int MaxSystemPromptLength = 8000;

    [HttpPut]
    [Authorize(Roles = nameof(UserRole.Admin))]
    public async Task<IActionResult> Update([FromBody] UpdateSettingsRequest request, CancellationToken ct)
    {
        if (Validate(request) is { } problem)
            return BadRequest(new { message = problem });

        var updated = await settings.UpdateAsync(new AppSettings(
            request.ContextSize,
            request.GpuLayers,
            request.Threads,
            request.Temperature,
            request.MaxTokens,
            request.EnableThinking,
            request.SystemPrompt!,
            request.ResponseLanguage ?? AppSettings.EnglishFirst), ct);

        return Ok(updated);
    }

    /// <summary>The first problem with the request, or null when it can be saved.</summary>
    internal static string? Validate(UpdateSettingsRequest request) => request switch
    {
        { ContextSize: < 256 or > 131072 } => "Context size must be between 256 and 131072.",
        { GpuLayers: < 0 or > 999 } => "GPU layers must be between 0 and 999.",
        { Threads: < 0 or > 256 } => "Threads must be between 0 and 256. 0 means automatic.",
        { Temperature: not (>= 0 and <= 2) } => "Temperature must be between 0 and 2.",
        { MaxTokens: < 1 or > 32768 } => "Max tokens must be between 1 and 32768.",
        _ when request.MaxTokens >= request.ContextSize => "Max tokens must be smaller than the context size.",
        { SystemPrompt: null } => "System prompt is required. It may be empty.",
        { SystemPrompt.Length: > MaxSystemPromptLength } =>
            $"System prompt must be at most {MaxSystemPromptLength} characters.",
        { ResponseLanguage: not (null or AppSettings.EnglishFirst or AppSettings.MatchUser) } =>
            $"Response language must be \"{AppSettings.EnglishFirst}\" or \"{AppSettings.MatchUser}\".",
        _ => null
    };
}
