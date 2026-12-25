using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace RudraAI.Api.Services;

public sealed record ChatTurn(string Role, string Content);

public sealed class CompletionRequest
{
    public required string Model { get; init; }
    public required IReadOnlyList<ChatTurn> Messages { get; init; }
    public double Temperature { get; init; } = 0.7;
    public int MaxTokens { get; init; } = 512;
    public double TopP { get; init; } = 0.95;
    public bool EnableThinking { get; init; }
}

public sealed record CompletionResult(string Content, string? Reasoning, int PromptTokens, int CompletionTokens, string FinishReason = "stop");

public sealed record StreamDelta(string? Text, string? Reasoning, int? PromptTokens = null, int? CompletionTokens = null, string? FinishReason = null);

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
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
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

        var content = message.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String
            ? c.GetString() ?? string.Empty
            : string.Empty;
        var reasoning = message.TryGetProperty("reasoning_content", out var r) && r.ValueKind == JsonValueKind.String
            ? r.GetString()
            : null;

        var promptTokens = 0;
        var completionTokens = 0;
        if (doc.RootElement.TryGetProperty("usage", out var usage))
        {
            promptTokens = usage.TryGetProperty("prompt_tokens", out var pt) ? pt.GetInt32() : 0;
            completionTokens = usage.TryGetProperty("completion_tokens", out var ctk) ? ctk.GetInt32() : 0;
        }

        // "length" means the answer was cut off. Callers rely on it to avoid using half an answer.
        return new CompletionResult(content, reasoning, promptTokens, completionTokens, FinishReasonOf(choice) ?? "stop");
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

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
                yield break;

            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.Ordinal))
                continue;

            var data = line[5..].Trim();
            if (data.Length == 0)
                continue;
            if (data == "[DONE]")
                yield break;

            StreamDelta? delta = null;
            try
            {
                using var doc = JsonDocument.Parse(data);

                int? promptTokens = null;
                int? completionTokens = null;
                if (doc.RootElement.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    promptTokens = usage.TryGetProperty("prompt_tokens", out var pt) && pt.ValueKind == JsonValueKind.Number ? pt.GetInt32() : null;
                    completionTokens = usage.TryGetProperty("completion_tokens", out var ctk) && ctk.ValueKind == JsonValueKind.Number ? ctk.GetInt32() : null;
                }

                if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0
                    && choices[0].TryGetProperty("delta", out var d))
                {
                    var text = d.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                    var reasoning = d.TryGetProperty("reasoning_content", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;

                    var finish = FinishReasonOf(choices[0]);

                    if (text is not null || reasoning is not null || finish is not null)
                        delta = new StreamDelta(text, reasoning, promptTokens, completionTokens, finish);
                }
                else if (promptTokens is not null || completionTokens is not null)
                {
                    delta = new StreamDelta(null, null, promptTokens, completionTokens);
                }
            }
            catch (JsonException)
            {
                continue;
            }

            if (delta is not null)
                yield return delta;
        }

        // llama.cpp sends final usage with the last chunk in some builds; nothing to emit here.
    }

    private static string? FinishReasonOf(JsonElement choice) =>
        choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null;

    private static JsonObject BuildPayload(CompletionRequest request, bool stream)
    {
        var messages = new JsonArray();
        foreach (var turn in request.Messages)
        {
            messages.Add(new JsonObject
            {
                ["role"] = turn.Role,
                ["content"] = turn.Content
            });
        }

        var payload = new JsonObject
        {
            ["model"] = request.Model,
            ["messages"] = messages,
            ["stream"] = stream,
            ["temperature"] = request.Temperature,
            ["max_tokens"] = request.MaxTokens,
            ["top_p"] = request.TopP
        };

        if (!request.EnableThinking)
            payload["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false };

        if (stream)
            payload["stream_options"] = new JsonObject { ["include_usage"] = true };

        return payload;
    }
}

public sealed class LlamaException(int statusCode, string body)
    : Exception($"llama.cpp returned {statusCode}: {Truncate(body)}")
{
    public int StatusCode { get; } = statusCode;

    private static string Truncate(string value) => value.Length <= 500 ? value : value[..500];
}
