using System.Net;
using System.Text;
using System.Text.Json;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Inference;

public class LlamaClientTests
{
    private static readonly CompletionRequest Request = new() { Model = "m", Messages = [new ChatTurn("user", "hi")] };

    [Fact]
    public async Task Stream_reports_an_error_sent_halfway_through_an_answer()
    {
        var seen = new List<string?>();

        var error = await Assert.ThrowsAsync<LlamaException>(async () =>
        {
            await foreach (var delta in Client(
                               """data: {"choices":[{"delta":{"content":"Hel"},"finish_reason":null}]}""",
                               """data: {"error":{"code":500,"message":"Context size has been exceeded.","type":"server_error"}}""")
                           .StreamAsync(Request, default))
                seen.Add(delta.Text);
        });

        Assert.Equal(["Hel"], seen);
        Assert.Equal("llama.cpp returned 500: Context size has been exceeded.", error.Message);
    }

    [Fact]
    public async Task Stream_that_ends_without_a_finish_reason_is_an_error()
    {
        var client = Client("""data: {"choices":[{"delta":{"content":"Hel"},"finish_reason":null}]}""");

        await Assert.ThrowsAsync<LlamaException>(async () =>
        {
            await foreach (var _ in client.StreamAsync(Request, default)) { }
        });
    }

    [Fact]
    public async Task Stream_reads_the_finish_reason_and_the_usage_chunk_after_it()
    {
        var deltas = new List<StreamDelta>();
        await foreach (var delta in Client(
                           """data: {"choices":[{"delta":{"content":"Hi"},"finish_reason":null}]}""",
                           """data: {"choices":[{"delta":{},"finish_reason":"length"}]}""",
                           """data: {"choices":[],"usage":{"prompt_tokens":7,"completion_tokens":2}}""",
                           "data: [DONE]")
                       .StreamAsync(Request, default))
            deltas.Add(delta);

        Assert.Equal("length", deltas[1].FinishReason);
        Assert.Equal((7, 2), (deltas[2].PromptTokens, deltas[2].CompletionTokens));
    }

    [Fact]
    public void Chunk_keeps_usage_and_timings_sent_with_the_finish_reason()
    {
        var delta = LlamaClient.ParseChunk("""
            {"choices":[{"delta":{},"finish_reason":"stop"}],"usage":{"prompt_tokens":30,"completion_tokens":5},
             "timings":{"cache_n":20,"prompt_n":10,"prompt_ms":50.5,"prompt_per_second":198,"predicted_n":5,"predicted_ms":100,"predicted_per_second":50}}
            """)!;

        Assert.Equal(("stop", 30, 5), (delta.FinishReason, delta.PromptTokens, delta.CompletionTokens));
        Assert.Equal(new InferenceTimings(20, 10, 50.5, 198, 5, 100, 50), delta.Timings);
    }

    [Fact]
    public void Chunk_with_a_role_only_delta_does_not_lose_its_usage()
    {
        var delta = LlamaClient.ParseChunk("""{"choices":[{"delta":{"role":"assistant"},"finish_reason":null}],"usage":{"prompt_tokens":3,"completion_tokens":0}}""");

        Assert.Equal(3, delta?.PromptTokens);
    }

    [Fact]
    public void Timings_stand_in_for_missing_usage()
    {
        var delta = LlamaClient.ParseChunk("""{"choices":[{"delta":{},"finish_reason":"stop"}],"timings":{"cache_n":20,"prompt_n":10,"predicted_n":5}}""")!;

        Assert.Equal((30, 5), (delta.PromptTokens, delta.CompletionTokens));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"choices":[{"delta":{"content":null},"finish_reason":null}],"usage":null}""")]
    public void Chunk_without_content_is_skipped(string data) => Assert.Null(LlamaClient.ParseChunk(data));

    [Fact]
    public void Payload_holds_only_the_sampling_values_that_are_set()
    {
        var plain = LlamaClient.BuildPayload(Request, stream: false);
        foreach (var name in new[] { "top_p", "top_k", "min_p", "presence_penalty", "frequency_penalty", "repeat_penalty", "stop" })
            Assert.False(plain.ContainsKey(name), name);

        var full = LlamaClient.BuildPayload(new CompletionRequest
        {
            Model = "m",
            Messages = Request.Messages,
            TopP = 0.8,
            TopK = 20,
            MinP = 0,
            PresencePenalty = 1.5,
            FrequencyPenalty = 0.1,
            RepeatPenalty = 1.05,
            Stop = ["<<<END>>>"]
        }, stream: false);

        Assert.Equal(
            """{"top_p":0.8,"top_k":20,"min_p":0,"presence_penalty":1.5,"frequency_penalty":0.1,"repeat_penalty":1.05}""",
            "{" + string.Join(',', full.Where(p => p.Key is "top_p" or "top_k" or "min_p" || p.Key.EndsWith("penalty"))
                .Select(p => $"\"{p.Key}\":{p.Value!.ToJsonString()}")) + "}");
        Assert.Equal("<<<END>>>", full["stop"]![0]!.GetValue<string>());
    }

    [Fact]
    public void Payload_holds_tools_and_the_answer_format_only_when_asked()
    {
        var plain = LlamaClient.BuildPayload(Request, stream: false);
        foreach (var name in new[] { "tools", "tool_choice", "parallel_tool_calls", "response_format" })
            Assert.False(plain.ContainsKey(name), name);
        Assert.Equal("""{"role":"user","content":"hi"}""", plain["messages"]![0]!.ToJsonString());

        static JsonElement Element(string json) => JsonDocument.Parse(json).RootElement;
        var full = LlamaClient.BuildPayload(new CompletionRequest
        {
            Model = "m",
            Messages =
            [
                new ChatTurn("assistant", "", Element("""[{"id":"a1","type":"function","function":{"name":"f","arguments":"{}"}}]""")),
                new ChatTurn("tool", "42", ToolCallId: "a1")
            ],
            Tools = Element("""[{"type":"function","function":{"name":"f"}}]"""),
            ToolChoice = "required",
            ParallelToolCalls = false,
            ResponseFormat = Element("""{"type":"json_object"}""")
        }, stream: true);

        Assert.Equal("""{"role":"assistant","content":"","tool_calls":[{"id":"a1","type":"function","function":{"name":"f","arguments":"{}"}}]}""", full["messages"]![0]!.ToJsonString());
        Assert.Equal("""{"role":"tool","content":"42","tool_call_id":"a1"}""", full["messages"]![1]!.ToJsonString());
        Assert.Equal("f", full["tools"]![0]!["function"]!["name"]!.GetValue<string>());
        Assert.Equal("required", full["tool_choice"]!.GetValue<string>());
        Assert.False(full["parallel_tool_calls"]!.GetValue<bool>());
        Assert.Equal("json_object", full["response_format"]!["type"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Payload_leaves_no_room_for_thoughts_when_thinking_is_off(bool thinking)
    {
        var payload = LlamaClient.BuildPayload(new CompletionRequest { Model = "m", Messages = Request.Messages, EnableThinking = thinking }, stream: false);

        Assert.Equal(thinking ? null : "0", payload["thinking_budget_tokens"]?.ToJsonString());
        Assert.Equal(thinking ? null : """{"enable_thinking":false}""", payload["chat_template_kwargs"]?.ToJsonString());
    }

    [Fact]
    public async Task A_whole_answer_keeps_its_tool_calls()
    {
        var client = Client("""{"choices":[{"finish_reason":"tool_calls","message":{"role":"assistant","content":null,"tool_calls":[{"id":"a1","type":"function","function":{"name":"f","arguments":"{}"}}]}}]}""");

        var result = await client.CompleteAsync(Request, default);

        Assert.Equal(("", "tool_calls"), (result.Content, result.FinishReason));
        Assert.Equal("a1", result.ToolCalls!.Value[0].GetProperty("id").GetString());
    }

    [Theory]
    [InlineData("qwen3-0.6b-q4_k_m", false, 0.7, 0.8, 20)]
    [InlineData("Qwen3-8B-Q4_K_M", true, 0.6, 0.95, 20)]
    [InlineData("gemma-3-12b-it-q4_k_m", false, 1.0, 0.95, 64)]
    public void Sampling_defaults_for_known_models(string slug, bool thinking, double temperature, double topP, int topK) =>
        Assert.Equal(new SamplingProfile(temperature, topP, topK, MinP: 0), SamplingDefaults.For(slug, thinking));

    [Theory]
    [InlineData("qwen2.5-7b")]
    [InlineData("qwen3.5-4b")]
    [InlineData("gemma-2-9b")]
    [InlineData("llama-3.2-3b")]
    public void No_sampling_defaults_for_other_models(string slug) => Assert.Null(SamplingDefaults.For(slug, thinking: false));

    private static LlamaClient Client(params string[] events) =>
        new(new HttpClient(new StubHandler(string.Join("\n\n", events) + "\n\n")) { BaseAddress = new Uri("http://127.0.0.1") });

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/event-stream") });
    }
}
