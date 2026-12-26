using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RudraAI.Api.Services;

/// <param name="ToolCalls">The calls an assistant asked for, in OpenAI's format.</param>
/// <param name="ToolCallId">On a tool's result: the call it answers.</param>
public sealed record ChatTurn(string Role, string Content, JsonElement? ToolCalls = null, string? ToolCallId = null);

public sealed class CompletionRequest
{
    public required string Model { get; init; }
    public required IReadOnlyList<ChatTurn> Messages { get; init; }
    public double Temperature { get; init; } = 0.7;
    public int MaxTokens { get; init; } = 512;
    public bool EnableThinking { get; init; }

    // Only the values that are set are sent; llama-server uses its own defaults for the others.
    public double? TopP { get; init; }
    public int? TopK { get; init; }
    public double? MinP { get; init; }
    public double? PresencePenalty { get; init; }
    public double? FrequencyPenalty { get; init; }
    public double? RepeatPenalty { get; init; }
    public IReadOnlyList<string>? Stop { get; init; }

    // Passed on as the client sent them; llama-server knows OpenAI's format.
    public JsonElement? Tools { get; init; }
    public string? ToolChoice { get; init; }
    public bool? ParallelToolCalls { get; init; }
    public JsonElement? ResponseFormat { get; init; }
}

public sealed record SamplingProfile(double Temperature, double TopP, int TopK, double MinP);

/// <summary>Sampling values recommended by the publishers of the model families this app is used with.</summary>
public static partial class SamplingDefaults
{
    /// <summary>Returns null for a model we have no recommendation for.</summary>
    public static SamplingProfile? For(string modelSlug, bool thinking)
    {
        if (Qwen3().IsMatch(modelSlug))
        {
            return thinking
                ? new SamplingProfile(Temperature: 0.6, TopP: 0.95, TopK: 20, MinP: 0)
                : new SamplingProfile(Temperature: 0.7, TopP: 0.8, TopK: 20, MinP: 0);
        }

        return Gemma3().IsMatch(modelSlug)
            ? new SamplingProfile(Temperature: 1.0, TopP: 0.95, TopK: 64, MinP: 0)
            : null;
    }

    // "qwen3-0.6b" but not "qwen3.5-..." or "qwen30b".
    [GeneratedRegex(@"qwen[-_]?3(?!\.?\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Qwen3();

    [GeneratedRegex(@"gemma[-_]?3(?!\.?\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Gemma3();
}

/// <summary>Speed measured by llama-server. PromptTokens excludes the CachedTokens it did not have to process again.</summary>
public sealed record InferenceTimings(
    int CachedTokens,
    int PromptTokens,
    double PromptMs,
    double PromptPerSecond,
    int CompletionTokens,
    double CompletionMs,
    double CompletionPerSecond);

public sealed record CompletionResult(
    string Content,
    string? Reasoning,
    int PromptTokens,
    int CompletionTokens,
    string FinishReason = "stop",
    InferenceTimings? Timings = null,
    JsonElement? ToolCalls = null);

public sealed record StreamDelta(
    string? Text,
    string? Reasoning,
    int? PromptTokens = null,
    int? CompletionTokens = null,
    string? FinishReason = null,
    InferenceTimings? Timings = null,
    JsonElement? ToolCalls = null);

/// <summary>HTTP client for the local llama.cpp server (OpenAI-compatible surface).</summary>
public sealed class LlamaClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public async Task<bool> IsHealthyAsync(CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync("/health", ct);
            if (!response.IsSuccessStatusCode)
                return false;

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return doc.RootElement.TryGetProperty("status", out var status) && status.GetString() == "ok";
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<string>> GetModelIdsAsync(CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await http.GetStringAsync("/v1/models", ct));
        if (!doc.RootElement.TryGetProperty("data", out var data))
            return [];

        return data.EnumerateArray()
            .Select(m => m.TryGetProperty("id", out var id) ? id.GetString() : null)
            .Where(id => id is not null)
            .Select(id => id!)
            .ToList();
    }

    public async Task<CompletionResult> CompleteAsync(CompletionRequest request, CancellationToken ct)
    {
        var payload = BuildPayload(request, stream: false);
        using var response = await http.PostAsJsonAsync("/v1/chat/completions", payload, Json, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
            throw new LlamaException((int)response.StatusCode, body);

        using var doc = JsonDocument.Parse(body);
        var choice = doc.RootElement.GetProperty("choices")[0];
        var message = choice.GetProperty("message");

        var (promptTokens, completionTokens, timings) = ReadCounts(doc.RootElement);

        // "length" means the answer was cut off. Callers rely on it to avoid using half an answer.
        return new CompletionResult(
            StringOf(message, "content") ?? string.Empty,
            StringOf(message, "reasoning_content"),
            promptTokens ?? 0,
            completionTokens ?? 0,
            StringOf(choice, "finish_reason") ?? "stop",
            timings,
            ToolCallsOf(message));
    }

    /// <summary>Streams deltas from llama-server, exposing text and reasoning separately.</summary>
    public async IAsyncEnumerable<StreamDelta> StreamAsync(
        CompletionRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = JsonContent.Create(BuildPayload(request, stream: true), options: Json)
        };

        using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(ct);
            throw new LlamaException((int)response.StatusCode, error);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        var finished = false;
        while (true)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(ct);
            }
            catch (IOException)
            {
                line = null; // the connection broke: llama-server crashed or was stopped
            }

            if (line is null)
            {
                // Without a finish reason this is half an answer, which must not pass for a whole one.
                if (!finished)
                    throw new LlamaException(LlamaException.Interrupted, "The model stopped before it finished the answer.");
                yield break;
            }

            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.Ordinal))
                continue;

            var data = line[5..].Trim();
            if (data.Length == 0)
                continue;
            if (data == "[DONE]")
                yield break;

            var delta = ParseChunk(data);
            if (delta is null)
                continue;

            finished |= delta.FinishReason is not null;
            yield return delta;
        }
    }

    /// <summary>
    /// Reads one stream event. Returns null when it holds nothing of interest, and throws when
    /// it is an error: llama-server reports a failure halfway through an answer that way.
    /// </summary>
    internal static StreamDelta? ParseChunk(string data)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(data);
        }
        catch (JsonException)
        {
            return null;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;

            if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                throw new LlamaException((int)(NumberOf(error, "code") ?? 500), data);

            string? text = null, reasoning = null, finish = null;
            JsonElement? toolCalls = null;
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                finish = StringOf(choices[0], "finish_reason");
                if (choices[0].TryGetProperty("delta", out var delta))
                {
                    text = StringOf(delta, "content");
                    reasoning = StringOf(delta, "reasoning_content");
                    toolCalls = ToolCallsOf(delta);
                }
            }

            var (promptTokens, completionTokens, timings) = ReadCounts(root);
            return text is null && reasoning is null && toolCalls is null && finish is null && promptTokens is null && completionTokens is null
                ? null
                : new StreamDelta(text, reasoning, promptTokens, completionTokens, finish, timings, toolCalls);
        }
    }

    /// <summary>Token counts from "usage", or from llama.cpp's own "timings" when usage is missing.</summary>
    private static (int? Prompt, int? Completion, InferenceTimings? Timings) ReadCounts(JsonElement root)
    {
        InferenceTimings? timings = null;
        if (root.TryGetProperty("timings", out var t) && t.ValueKind == JsonValueKind.Object)
        {
            timings = new InferenceTimings(
                (int)(NumberOf(t, "cache_n") ?? 0),
                (int)(NumberOf(t, "prompt_n") ?? 0),
                NumberOf(t, "prompt_ms") ?? 0,
                NumberOf(t, "prompt_per_second") ?? 0,
                (int)(NumberOf(t, "predicted_n") ?? 0),
                NumberOf(t, "predicted_ms") ?? 0,
                NumberOf(t, "predicted_per_second") ?? 0);
        }

        root.TryGetProperty("usage", out var usage);
        return (
            (int?)NumberOf(usage, "prompt_tokens") ?? timings?.CachedTokens + timings?.PromptTokens,
            (int?)NumberOf(usage, "completion_tokens") ?? timings?.CompletionTokens,
            timings);
    }

    /// <summary>A copy, because the document it was read from is gone by the time it is used.</summary>
    private static JsonElement? ToolCallsOf(JsonElement message) =>
        message.ValueKind == JsonValueKind.Object && message.TryGetProperty("tool_calls", out var calls)
        && calls.ValueKind == JsonValueKind.Array && calls.GetArrayLength() > 0
            ? calls.Clone()
            : null;

    private static string? StringOf(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static double? NumberOf(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    internal static JsonObject BuildPayload(CompletionRequest request, bool stream)
    {
        var messages = new JsonArray();
        foreach (var turn in request.Messages)
        {
            var message = new JsonObject
            {
                ["role"] = turn.Role,
                ["content"] = turn.Content
            };
            if (turn.ToolCalls is { } calls)
                message["tool_calls"] = JsonArray.Create(calls);
            if (turn.ToolCallId is not null)
                message["tool_call_id"] = turn.ToolCallId;
            messages.Add(message);
        }

        var payload = new JsonObject
        {
            ["model"] = request.Model,
            ["messages"] = messages,
            ["stream"] = stream,
            ["temperature"] = request.Temperature,
            ["max_tokens"] = request.MaxTokens
        };

        void AddIfSet(string name, JsonNode? value)
        {
            if (value is not null)
                payload[name] = value;
        }

        AddIfSet("top_p", request.TopP);
        AddIfSet("top_k", request.TopK);
        AddIfSet("min_p", request.MinP);
        AddIfSet("presence_penalty", request.PresencePenalty);
        AddIfSet("frequency_penalty", request.FrequencyPenalty);
        AddIfSet("repeat_penalty", request.RepeatPenalty);

        if (request.Stop is { Count: > 0 })
            payload["stop"] = new JsonArray([.. request.Stop.Select(s => (JsonNode)s)]);

        if (request.Tools is { } tools)
        {
            payload["tools"] = JsonArray.Create(tools);
            AddIfSet("tool_choice", request.ToolChoice);
            AddIfSet("parallel_tool_calls", request.ParallelToolCalls);
        }

        if (request.ResponseFormat is { } format)
            payload["response_format"] = JsonObject.Create(format);

        if (!request.EnableThinking)
        {
            payload["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };
            // A fixed answer format still leaves room for thoughts before the answer. Gemma then writes
            // its thoughts until max_tokens and never gets to the answer, unless they are cut off here.
            payload["thinking_budget_tokens"] = 0;
        }

        if (stream)
            payload["stream_options"] = new JsonObject { ["include_usage"] = true };

        return payload;
    }
}

public sealed class LlamaException(int statusCode, string body)
    : Exception($"llama.cpp returned {statusCode}: {ServerMessage(body) ?? Truncate(body)}")
{
    /// <summary>Used when llama-server stops in the middle of an answer.</summary>
    public const int Interrupted = 502;

    public int StatusCode { get; } = statusCode;

    /// <summary>The message llama-server gave, or null when it sent something else, such as cut-off JSON.</summary>
    public string? Detail { get; } = ServerMessage(body);

    private static string Truncate(string value) => value.Length <= 500 ? value : value[..500];

    /// <summary>llama-server answers {"error":{"message":"..."}}; people should see only the message.</summary>
    private static string? ServerMessage(string body)
    {
        try
        {
            var message = JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>();
            return string.IsNullOrWhiteSpace(message) ? null : Truncate(message);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
