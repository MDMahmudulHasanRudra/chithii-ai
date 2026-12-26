using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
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
    public string? Role { get; set; } = "user";

    /// <summary>A string, or an array of parts such as {"type":"text","text":"..."}.</summary>
    public JsonElement Content { get; set; }

    /// <summary>On an assistant message: the tools it asked for.</summary>
    [JsonPropertyName("tool_calls")]
    public JsonElement ToolCalls { get; set; }

    /// <summary>On a tool message: the call it answers.</summary>
    [JsonPropertyName("tool_call_id")]
    public string? ToolCallId { get; set; }
}

public sealed class OpenAiStreamOptions
{
    [JsonPropertyName("include_usage")]
    public bool? IncludeUsage { get; set; }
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

    [JsonPropertyName("top_p")]
    public double? TopP { get; set; }

    [JsonPropertyName("max_tokens")]
    public int? MaxTokens { get; set; }

    /// <summary>The newer name of max_tokens. It wins when both are sent.</summary>
    [JsonPropertyName("max_completion_tokens")]
    public int? MaxCompletionTokens { get; set; }

    /// <summary>A string or an array of strings.</summary>
    public JsonElement Stop { get; set; }

    public bool? Stream { get; set; }

    [JsonPropertyName("stream_options")]
    public OpenAiStreamOptions? StreamOptions { get; set; }

    [JsonPropertyName("chat_template_kwargs")]
    public ChatTemplateKwargs? ChatTemplateKwargs { get; set; }

    /// <summary>An array of {"type":"function","function":{"name":"...","parameters":{...}}}.</summary>
    public JsonElement Tools { get; set; }

    /// <summary>"auto", "none", "required", or {"type":"function","function":{"name":"..."}}.</summary>
    [JsonPropertyName("tool_choice")]
    public JsonElement ToolChoice { get; set; }

    [JsonPropertyName("parallel_tool_calls")]
    public bool? ParallelToolCalls { get; set; }

    /// <summary>{"type":"text"}, {"type":"json_object"} or {"type":"json_schema","json_schema":{"schema":{...}}}.</summary>
    [JsonPropertyName("response_format")]
    public JsonElement ResponseFormat { get; set; }
}

/// <summary>The tools of a request, ready for llama-server.</summary>
internal sealed record OfferedTools(JsonElement? Tools, string? Choice);

/// <summary>OpenAI-compatible surface. Compatible with the subset we implement, not the whole spec.</summary>
[ApiController]
[Route("v1")]
[Authorize(Policy = "ApiOrAdmin")]
public class OpenAiCompatController(
    RudraDbContext db,
    LlamaClient llama,
    LlamaServerManager manager,
    SettingsService settingsService,
    UsageLogger usageLogger,
    ILogger<OpenAiCompatController> logger) : ControllerBase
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
        if (!TryReadTurns(request.Messages, out var turns, out var problem)
            || !TryReadStop(request.Stop, out var stop, out problem)
            || !TryReadTools(request.Tools, request.ToolChoice, out var offered, out problem)
            || !TryReadFormat(request.ResponseFormat, out var format, out problem)
            || !AreNumbersValid(request, out problem))
            return BadRequest(Error(problem, "invalid_request_error"));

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

        // Another model may have been loaded while this request waited.
        status = manager.Status;
        if (!status.Running || status.ModelSlug is null)
            return StatusCode(503, Error("No model is loaded on this instance.", "service_unavailable"));

        var settings = await settingsService.GetAsync(ct);
        var thinking = request.ChatTemplateKwargs?.EnableThinking ?? settings.EnableThinking;
        var sampling = SamplingDefaults.For(status.ModelSlug, thinking);
        var completionRequest = new CompletionRequest
        {
            // Only one model is loaded at a time, so it answers whatever name the client asked for.
            Model = status.ModelSlug,
            Messages = turns,
            Temperature = request.Temperature ?? settings.Temperature,
            MaxTokens = request.MaxCompletionTokens ?? request.MaxTokens ?? settings.MaxTokens,
            TopP = request.TopP ?? sampling?.TopP,
            TopK = sampling?.TopK,
            MinP = sampling?.MinP,
            Stop = stop,
            Tools = offered.Tools,
            ToolChoice = offered.Choice,
            ParallelToolCalls = request.ParallelToolCalls,
            ResponseFormat = format,
            EnableThinking = thinking
        };

        var apiKeyId = Guid.TryParse(User.FindFirstValue("api_key_id"), out var keyId) ? keyId : (Guid?)null;

        return request.Stream is true
            ? await StreamAsync(completionRequest, request.StreamOptions?.IncludeUsage is true, apiKeyId, ct)
            : await CompleteAsync(completionRequest, apiKeyId, ct);
    }

    private async Task<IActionResult> CompleteAsync(CompletionRequest completionRequest, Guid? apiKeyId, CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        CompletionResult result;
        try
        {
            result = await llama.CompleteAsync(completionRequest, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return await FailAsync(ex, apiKeyId, stopwatch);
        }

        await RecordAsync(200, result.PromptTokens, result.CompletionTokens, stopwatch, apiKeyId);

        var message = new Dictionary<string, object?>
        {
            ["role"] = "assistant",
            ["content"] = result.Content,
            ["reasoning_content"] = result.Reasoning
        };
        // Left out when there are none: some clients take any "tool_calls" as a wish to call one.
        if (result.ToolCalls is { } calls)
            message["tool_calls"] = calls;

        return Ok(new
        {
            id = NewCompletionId(),
            @object = "chat.completion",
            created = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            model = completionRequest.Model,
            choices = new[]
            {
                new
                {
                    index = 0,
                    message,
                    finish_reason = result.FinishReason
                }
            },
            usage = Usage(result.PromptTokens, result.CompletionTokens)
        });
    }

    private async Task<IActionResult> StreamAsync(
        CompletionRequest completionRequest,
        bool includeUsage,
        Guid? apiKeyId,
        CancellationToken ct)
    {
        var stopwatch = Stopwatch.StartNew();
        await using var chunks = llama.StreamAsync(completionRequest, ct).GetAsyncEnumerator(ct);

        // llama.cpp refuses a request before its first chunk. Wait for that chunk, so that a
        // refusal is a normal HTTP error and not a stream that starts with 200.
        bool more;
        try
        {
            more = await chunks.MoveNextAsync();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return await FailAsync(ex, apiKeyId, stopwatch);
        }

        Response.Headers.ContentType = "text/event-stream";
        // no-transform: a proxy that compresses the stream would hold it back until the end.
        Response.Headers.CacheControl = "no-cache, no-transform";
        Response.Headers["X-Accel-Buffering"] = "no";
        HttpContext.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpResponseBodyFeature>()?.DisableBuffering();

        var outcome = await RelayAsync(chunks, more, completionRequest, includeUsage, Response, logger, ct);
        if (outcome is not null)
            await RecordAsync(outcome.StatusCode, outcome.PromptTokens, outcome.CompletionTokens, stopwatch, apiKeyId);

        return new EmptyResult();
    }

    internal sealed record StreamOutcome(int StatusCode, int PromptTokens, int CompletionTokens);

    /// <summary>
    /// Passes chunks on in OpenAI format. A failure ends as an error chunk. Returns null when the client left.
    /// </summary>
    /// <param name="chunks">Already moved to its first chunk; <paramref name="more"/> is the result of that.</param>
    internal static async Task<StreamOutcome?> RelayAsync(
        IAsyncEnumerator<StreamDelta> chunks,
        bool more,
        CompletionRequest completionRequest,
        bool includeUsage,
        HttpResponse response,
        ILogger logger,
        CancellationToken ct)
    {
        var completionId = NewCompletionId();
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var text = new StringBuilder();
        int? promptTokens = null;
        int? completionTokens = null;
        string? finishReason = null;

        async Task WriteAsync(string data)
        {
            await response.WriteAsync($"data: {data}\n\n", ct);
            await response.Body.FlushAsync(ct);
        }

        Task WriteChunkAsync(object delta, string? finish) => WriteAsync(JsonSerializer.Serialize(new
        {
            id = completionId,
            @object = "chat.completion.chunk",
            created,
            model = completionRequest.Model,
            choices = new[] { new { index = 0, delta, finish_reason = finish } }
        }, Json));

        StreamOutcome Outcome(int statusCode) => new(
            statusCode,
            promptTokens ?? completionRequest.Messages.Sum(m => ChatPromptBuilder.EstimateTokens(m.Content)),
            completionTokens ?? ChatPromptBuilder.EstimateTokens(text.ToString()));

        try
        {
            await WriteChunkAsync(new { role = "assistant", content = string.Empty }, null);

            while (more)
            {
                var chunk = chunks.Current;
                if (chunk.Reasoning is not null)
                {
                    text.Append(chunk.Reasoning);
                    await WriteChunkAsync(new { reasoning_content = chunk.Reasoning }, null);
                }

                if (chunk.Text is not null)
                {
                    text.Append(chunk.Text);
                    await WriteChunkAsync(new { content = chunk.Text }, null);
                }

                if (chunk.ToolCalls is { } calls)
                {
                    text.Append(calls.GetRawText());
                    await WriteChunkAsync(new { tool_calls = calls }, null);
                }

                promptTokens = chunk.PromptTokens ?? promptTokens;
                completionTokens = chunk.CompletionTokens ?? completionTokens;
                finishReason = chunk.FinishReason ?? finishReason;
                more = await chunks.MoveNextAsync();
            }

            if (finishReason is null)
                throw new IOException("The inference server stopped before the answer was complete.");

            await WriteChunkAsync(new { }, finishReason);

            var outcome = Outcome(200);
            if (includeUsage)
            {
                await WriteAsync(JsonSerializer.Serialize(new
                {
                    id = completionId,
                    @object = "chat.completion.chunk",
                    created,
                    model = completionRequest.Model,
                    choices = Array.Empty<object>(),
                    usage = Usage(outcome.PromptTokens, outcome.CompletionTokens)
                }, Json));
            }

            await WriteAsync("[DONE]");
            return outcome;
        }
        catch (Exception) when (ct.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            var (statusCode, error) = Describe(ex);
            logger.LogError(ex, "Streamed completion failed");

            try
            {
                await WriteAsync(JsonSerializer.Serialize(error, Json));
                await WriteAsync("[DONE]");
            }
            catch (Exception writeError) when (writeError is OperationCanceledException or IOException)
            {
                // The client is gone as well.
            }

            return Outcome(statusCode);
        }
    }

    private async Task<IActionResult> FailAsync(Exception exception, Guid? apiKeyId, Stopwatch stopwatch)
    {
        var (statusCode, error) = Describe(exception);
        logger.LogError(exception, "Completion failed with {StatusCode}", statusCode);
        await RecordAsync(statusCode, 0, 0, stopwatch, apiKeyId);
        return StatusCode(statusCode, error);
    }

    internal static (int StatusCode, object Error) Describe(Exception exception) => exception switch
    {
        LlamaException when ChatPromptBuilder.IsContextOverflow(exception) => (400, Error(
            "The messages are too long for the context size of the loaded model. Shorten them, or raise the context size.",
            "invalid_request_error", "context_length_exceeded", "messages")),
        // The request itself does not work for this model, for example a schema it cannot follow.
        LlamaException { StatusCode: 400 } => (400, Error(exception.Message, "invalid_request_error")),
        LlamaException => (502, Error(exception.Message, "upstream_error")),
        _ => (502, Error("The inference server did not give a complete answer. Try again.", "upstream_error"))
    };

    /// <summary>An answer that is ready must not be lost because its usage row could not be written.</summary>
    private async Task RecordAsync(int statusCode, int promptTokens, int completionTokens, Stopwatch stopwatch, Guid? apiKeyId)
    {
        try
        {
            await usageLogger.RecordAsync("/v1/chat/completions", statusCode, promptTokens, completionTokens,
                (int)stopwatch.ElapsedMilliseconds, apiKeyId, ct: CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not record usage");
        }
    }

    internal static bool AreNumbersValid(OpenAiChatRequest request, [NotNullWhen(false)] out string? problem)
    {
        problem = request switch
        {
            { Temperature: < 0 or > 2 } => "temperature must be between 0 and 2.",
            { MaxTokens: < 1 } => "max_tokens must be at least 1.",
            { MaxCompletionTokens: < 1 } => "max_completion_tokens must be at least 1.",
            _ => null
        };
        return problem is null;
    }

    internal static bool TryReadTurns(
        IReadOnlyList<OpenAiMessage>? messages,
        out List<ChatTurn> turns,
        [NotNullWhen(false)] out string? problem)
    {
        turns = [];
        problem = null;

        if (messages is null || messages.Count == 0)
        {
            problem = "messages is required.";
            return false;
        }

        for (var i = 0; i < messages.Count; i++)
        {
            var role = messages[i]?.Role?.ToLowerInvariant() switch
            {
                "developer" => "system", // the newer OpenAI name; chat templates only know "system"
                "system" => "system",
                "user" => "user",
                "assistant" => "assistant",
                "tool" => "tool",
                _ => null
            };

            if (role is null)
            {
                problem = $"messages[{i}].role must be system, developer, user, assistant or tool.";
                return false;
            }

            if (!TryReadContent(messages[i].Content, out var content, out var contentProblem))
            {
                problem = $"messages[{i}].content {contentProblem}";
                return false;
            }

            JsonElement? toolCalls = null;
            if (role == "assistant" && messages[i].ToolCalls is { ValueKind: not (JsonValueKind.Undefined or JsonValueKind.Null) } calls)
            {
                if (calls.ValueKind != JsonValueKind.Array || !calls.EnumerateArray().All(IsFunction))
                {
                    problem = $"messages[{i}].tool_calls must be an array of {{\"id\":\"...\",\"type\":\"function\",\"function\":{{\"name\":\"...\",\"arguments\":\"...\"}}}}.";
                    return false;
                }

                if (calls.GetArrayLength() > 0)
                    toolCalls = calls;
            }

            // A call often comes without text, and a tool may find nothing. Leaving either out would break the pair.
            if (toolCalls is not null || role == "tool" || !string.IsNullOrWhiteSpace(content))
                turns.Add(new ChatTurn(role, content, toolCalls, role == "tool" ? messages[i].ToolCallId : null));
        }

        if (turns.Count > 0)
            return true;

        problem = "messages must contain at least one message with text.";
        return false;
    }

    private static bool TryReadContent(JsonElement content, out string text, [NotNullWhen(false)] out string? problem)
    {
        text = string.Empty;
        problem = null;

        if (content.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return true;

        if (content.ValueKind == JsonValueKind.String)
            return TryReadString(content, out text, out problem);

        if (content.ValueKind != JsonValueKind.Array)
        {
            problem = "must be a string or an array of text parts.";
            return false;
        }

        var parts = new List<string>();
        foreach (var part in content.EnumerateArray())
        {
            var hasType = part.ValueKind == JsonValueKind.Object
                && part.TryGetProperty("type", out var typeName) && typeName.ValueKind == JsonValueKind.String;

            if (hasType && !part.GetProperty("type").ValueEquals("text"))
            {
                problem = "can only have parts of type \"text\". This server does not read images, audio or files.";
                return false;
            }

            if (!hasType || !part.TryGetProperty("text", out var value) || value.ValueKind != JsonValueKind.String)
            {
                problem = "has a part that is not {\"type\":\"text\",\"text\":\"...\"}.";
                return false;
            }

            if (!TryReadString(value, out var partText, out problem))
                return false;

            parts.Add(partText);
        }

        text = string.Join('\n', parts);
        return true;
    }

    internal static bool TryReadStop(JsonElement stop, out IReadOnlyList<string>? values, [NotNullWhen(false)] out string? problem)
    {
        values = null;
        problem = null;

        if (stop.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return true;

        JsonElement[] items = stop.ValueKind == JsonValueKind.Array ? [.. stop.EnumerateArray()] : [stop];
        var list = new List<string>();
        foreach (var item in items)
        {
            if (item.ValueKind != JsonValueKind.String || !TryReadString(item, out var value, out _))
            {
                problem = "stop must be a string or an array of strings.";
                return false;
            }

            // An empty stop text would match everywhere.
            if (value.Length > 0)
                list.Add(value);
        }

        if (list.Count > 0)
            values = list;
        return true;
    }

    internal static bool TryReadTools(
        JsonElement tools,
        JsonElement choice,
        out OfferedTools offered,
        [NotNullWhen(false)] out string? problem)
    {
        offered = new OfferedTools(null, null);
        problem = null;

        if (tools.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return true;

        if (tools.ValueKind != JsonValueKind.Array || !tools.EnumerateArray().All(IsFunction))
        {
            problem = "tools must be an array of {\"type\":\"function\",\"function\":{\"name\":\"...\",\"parameters\":{...}}}.";
            return false;
        }

        if (tools.GetArrayLength() == 0)
            return true;

        switch (choice.ValueKind)
        {
            case JsonValueKind.Undefined or JsonValueKind.Null:
                offered = new OfferedTools(tools, null);
                return true;

            case JsonValueKind.String when choice.GetString() is "auto" or "none" or "required":
                offered = new OfferedTools(tools, choice.GetString());
                return true;

            // llama-server knows only the words, so a named tool becomes the only one there is.
            case JsonValueKind.Object when IsFunction(choice):
                var name = NameOf(choice);
                var named = tools.EnumerateArray().Where(t => NameOf(t) == name).ToArray();
                if (named.Length > 0)
                {
                    offered = new OfferedTools(JsonSerializer.SerializeToElement(named), "required");
                    return true;
                }

                problem = "tool_choice names a tool that is not in tools.";
                return false;

            default:
                problem = "tool_choice must be \"auto\", \"none\", \"required\" or {\"type\":\"function\",\"function\":{\"name\":\"...\"}}.";
                return false;
        }
    }

    internal static bool TryReadFormat(JsonElement format, out JsonElement? value, [NotNullWhen(false)] out string? problem)
    {
        value = null;
        problem = null;

        if (format.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return true;

        var type = format.ValueKind == JsonValueKind.Object && format.TryGetProperty("type", out var name) && name.ValueKind == JsonValueKind.String
            ? name.GetString()
            : null;
        if (type is not ("text" or "json_object" or "json_schema"))
        {
            problem = "response_format.type must be \"text\", \"json_object\" or \"json_schema\".";
            return false;
        }

        if (type != "text")
            value = format;
        return true;
    }

    private static bool IsFunction(JsonElement item) => !string.IsNullOrWhiteSpace(NameOf(item));

    private static string? NameOf(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object
        && item.TryGetProperty("function", out var function) && function.ValueKind == JsonValueKind.Object
        && function.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String
        && TryReadString(name, out var text, out _)
            ? text
            : null;

    private static bool TryReadString(JsonElement element, out string text, [NotNullWhen(false)] out string? problem)
    {
        try
        {
            text = element.GetString() ?? string.Empty;
            problem = null;
            return true;
        }
        catch (InvalidOperationException)
        {
            // Half of an emoji, for example from a client that cut its text at a fixed length.
            text = string.Empty;
            problem = "is not valid Unicode text.";
            return false;
        }
    }

    private static string NewCompletionId() => "chatcmpl-" + Guid.NewGuid().ToString("n")[..24];

    private static object Usage(int promptTokens, int completionTokens) => new
    {
        prompt_tokens = promptTokens,
        completion_tokens = completionTokens,
        total_tokens = promptTokens + completionTokens
    };

    private static object Error(string message, string type, string? code = null, string? param = null) =>
        new { error = new { message, type, param, code } };
}
