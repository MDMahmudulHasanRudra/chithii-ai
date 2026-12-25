using System.Diagnostics;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RudraAI.Api.Data;
using RudraAI.Api.Services;

namespace RudraAI.Api.Controllers;

public sealed class OpenAiMessage
{
    public string Role { get; set; } = "user";
    public string Content { get; set; } = string.Empty;
}

public sealed class ChatTemplateKwargs
{
    [JsonPropertyName("enable_thinking")]
    public bool? EnableThinking { get; set; }
}

public sealed class OpenAiChatRequest
{
    public string? Model { get; set; }
    public List<OpenAiMessage>? Messages { get; set; }
    public double? Temperature { get; set; }
    public double? TopP { get; set; }

    [JsonPropertyName("max_tokens")]
    public int? MaxTokens { get; set; }

    public bool? Stream { get; set; }

    [JsonPropertyName("chat_template_kwargs")]
    public ChatTemplateKwargs? ChatTemplateKwargs { get; set; }
}

/// <summary>OpenAI-compatible surface. Compatible with the subset we implement, not the whole spec.</summary>
[ApiController]
[Route("v1")]
[Authorize(Policy = "ApiOrAdmin")]
public class OpenAiCompatController(
    RudraDbContext db,
    LlamaClient llama,
    LlamaServerManager manager,
    SettingsService settingsService,
    UsageLogger usageLogger) : ControllerBase
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [HttpGet("models")]
    public async Task<IActionResult> Models(CancellationToken ct)
    {
        var models = await db.Models.AsNoTracking()
            .Where(m => m.IsEnabled)
            .OrderBy(m => m.Slug)
            .Select(m => new { m.Slug, m.CreatedAt })
            .ToListAsync(ct);

        return Ok(new
        {
            @object = "list",
            data = models.Select(m => new
            {
                id = m.Slug,
                @object = "model",
                created = m.CreatedAt.ToUnixTimeSeconds(),
                owned_by = "rudra"
            })
        });
    }

    [HttpPost("chat/completions")]
    public async Task<IActionResult> ChatCompletions([FromBody] OpenAiChatRequest request, CancellationToken ct)
    {
        if (request.Messages is null || request.Messages.Count == 0)
            return BadRequest(Error("messages is required.", "invalid_request_error"));

        var status = manager.Status;
        if (!status.Running || status.ModelSlug is null)
            return StatusCode(503, Error("No model is loaded on this instance.", "service_unavailable"));

        try
        {
            await manager.WaitUntilReadyAsync(ct);
        }
        catch (InvalidOperationException ex)
        {
            return StatusCode(503, Error(ex.Message, "service_unavailable"));
        }

        var settings = await settingsService.GetAsync(ct);
        var turns = request.Messages
            .Where(m => !string.IsNullOrWhiteSpace(m.Content))
            .Select(m => new ChatTurn(m.Role, m.Content))
            .ToList();

        var completionRequest = new CompletionRequest
        {
            Model = request.Model ?? status.ModelSlug,
            Messages = turns,
            Temperature = request.Temperature ?? settings.Temperature,
            MaxTokens = request.MaxTokens ?? settings.MaxTokens,
            TopP = request.TopP ?? 0.95,
            EnableThinking = request.ChatTemplateKwargs?.EnableThinking ?? settings.EnableThinking
        };

        var apiKeyId = Guid.TryParse(User.FindFirstValue("api_key_id"), out var keyId) ? keyId : (Guid?)null;
        var completionId = "chatcmpl-" + Guid.NewGuid().ToString("n")[..24];
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var stopwatch = Stopwatch.StartNew();

        if (request.Stream is true)
            return await StreamAsync(completionRequest, completionId, created, apiKeyId, stopwatch, ct);

        try
        {
            var result = await llama.CompleteAsync(completionRequest, ct);
            stopwatch.Stop();

            await usageLogger.RecordAsync("/v1/chat/completions", 200, result.PromptTokens, result.CompletionTokens,
                (int)stopwatch.ElapsedMilliseconds, apiKeyId, modelId: null, ct: ct);

            return Ok(new
            {
                id = completionId,
                @object = "chat.completion",
                created,
                model = completionRequest.Model,
                choices = new[]
                {
                    new
                    {
                        index = 0,
                        message = new
                        {
                            role = "assistant",
                            content = result.Content,
                            reasoning_content = result.Reasoning
                        },
                        finish_reason = result.FinishReason
                    }
                },
                usage = new
                {
                    prompt_tokens = result.PromptTokens,
                    completion_tokens = result.CompletionTokens,
                    total_tokens = result.PromptTokens + result.CompletionTokens
                }
            });
        }
        catch (LlamaException ex)
        {
            stopwatch.Stop();
            await usageLogger.RecordAsync("/v1/chat/completions", 502, 0, 0, (int)stopwatch.ElapsedMilliseconds, apiKeyId, ct: ct);
            return StatusCode(502, Error(ex.Message, "upstream_error"));
        }
    }

    private async Task<IActionResult> StreamAsync(
        CompletionRequest completionRequest,
        string completionId,
        long created,
        Guid? apiKeyId,
        Stopwatch stopwatch,
        CancellationToken ct)
    {
        Response.Headers.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers["X-Accel-Buffering"] = "no";
        HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();

        var text = new StringBuilder();
        int? promptTokens = null;
        int? completionTokens = null;
        string? finishReason = null;

        async Task WriteChunkAsync(object delta, string? finish)
        {
            var payload = new
            {
                id = completionId,
                @object = "chat.completion.chunk",
                created,
                model = completionRequest.Model,
                choices = new[] { new { index = 0, delta, finish_reason = finish } }
            };

            await Response.WriteAsync($"data: {JsonSerializer.Serialize(payload, Json)}\n\n", ct);
            await Response.Body.FlushAsync(ct);
        }

        try
        {
            await WriteChunkAsync(new { role = "assistant", content = string.Empty }, null);

            await foreach (var chunk in llama.StreamAsync(completionRequest, ct))
            {
                if (chunk.Reasoning is not null)
                    await WriteChunkAsync(new { reasoning_content = chunk.Reasoning }, null);

                if (chunk.Text is not null)
                {
                    text.Append(chunk.Text);
                    await WriteChunkAsync(new { content = chunk.Text }, null);
                }

                promptTokens ??= chunk.PromptTokens;
                completionTokens ??= chunk.CompletionTokens;
                finishReason = chunk.FinishReason ?? finishReason;
            }

            await WriteChunkAsync(new { }, finishReason ?? "stop");
            await Response.WriteAsync("data: [DONE]\n\n", ct);
            await Response.Body.FlushAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return new EmptyResult();
        }
        catch (Exception ex) when (ex is LlamaException or HttpRequestException)
        {
            await Response.WriteAsync($"data: {JsonSerializer.Serialize(new { error = new { message = ex.Message, type = "upstream_error" } }, Json)}\n\n", ct);
            await Response.WriteAsync("data: [DONE]\n\n", ct);
        }

        stopwatch.Stop();
        await usageLogger.RecordAsync(
            "/v1/chat/completions",
            200,
            promptTokens ?? Math.Max(1, completionRequest.Messages.Sum(m => m.Content.Length) / 4),
            completionTokens ?? Math.Max(1, text.Length / 4),
            (int)stopwatch.ElapsedMilliseconds,
            apiKeyId,
            ct: CancellationToken.None);

        return new EmptyResult();
    }

    private static object Error(string message, string type) => new { error = new { message, type } };
}
