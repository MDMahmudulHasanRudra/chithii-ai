using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using RudraAI.Api.Controllers;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Chat;

public class OpenAiCompatTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static readonly CompletionRequest Request = new() { Model = "tiny", Messages = [new("user", "Hello")] };

    private static OpenAiChatRequest Parse(string json) => JsonSerializer.Deserialize<OpenAiChatRequest>(json, Web)!;

    private static string? Problem(string messages)
    {
        Assert.False(OpenAiCompatController.TryReadTurns(Parse($$"""{"messages":{{messages}}}""").Messages, out _, out var problem));
        return problem;
    }

    [Fact]
    public void Snake_case_options_are_read()
    {
        var request = Parse("""{"top_p":0.5,"max_tokens":10,"max_completion_tokens":20,"stream_options":{"include_usage":true}}""");

        Assert.Equal(0.5, request.TopP);
        Assert.Equal(10, request.MaxTokens);
        Assert.Equal(20, request.MaxCompletionTokens);
        Assert.True(request.StreamOptions!.IncludeUsage);
    }

    [Fact]
    public void Text_content_is_read_as_a_string_or_as_parts()
    {
        var messages = Parse("""
            {"messages":[
              {"role":"developer","content":"Be brief."},
              {"role":"user","content":[{"type":"text","text":"One"},{"type":"text","text":"Two"}]},
              {"role":"assistant","content":null},
              {"content":"No role means user"}
            ]}
            """).Messages;

        Assert.True(OpenAiCompatController.TryReadTurns(messages, out var turns, out _));
        Assert.Equal([new("system", "Be brief."), new("user", "One\nTwo"), new("user", "No role means user")], turns);
    }

    [Theory]
    [InlineData("""[{"role":"user","content":[{"type":"image_url","image_url":{"url":"x"}}]}]""", "images")]
    [InlineData("""[{"role":"user","content":[{"type":"input_audio","input_audio":{}}]}]""", "audio")]
    [InlineData("""[{"role":"user","content":[{"type":"text"}]}]""", "messages[0].content")]
    [InlineData("""[{"role":"user","content":["text"]}]""", "messages[0].content")]
    [InlineData("""[{"role":"user","content":5}]""", "messages[0].content")]
    [InlineData("""[{"role":"user","content":"\ud83d"}]""", "Unicode")]
    [InlineData("""[{"role":"robot","content":"hi"}]""", "messages[0].role")]
    [InlineData("""[{"role":null,"content":"hi"}]""", "messages[0].role")]
    [InlineData("[null]", "messages[0].role")]
    [InlineData("""[{"role":"user","content":"  "}]""", "at least one message")]
    [InlineData("[]", "messages is required")]
    [InlineData("null", "messages is required")]
    public void Bad_messages_get_a_clear_answer(string messages, string expected) => Assert.Contains(expected, Problem(messages));

    [Fact]
    public void Stop_is_a_string_or_an_array()
    {
        static IReadOnlyList<string>? Read(string json)
        {
            Assert.True(OpenAiCompatController.TryReadStop(Parse(json).Stop, out var values, out _));
            return values;
        }

        Assert.Equal(["END"], Read("""{"stop":"END"}"""));
        Assert.Equal(["a", "b"], Read("""{"stop":["a","","b"]}"""));
        Assert.Null(Read("""{"stop":null}"""));
        Assert.Null(Read("{}"));
        Assert.False(OpenAiCompatController.TryReadStop(Parse("""{"stop":[1]}""").Stop, out _, out _));
    }

    private const string Audit = """{"type":"function","function":{"name":"run_audit","parameters":{"type":"object","properties":{}}}}""";
    private const string Search = """{"type":"function","function":{"name":"search"}}""";
    private const string Call = """{"id":"a1","type":"function","function":{"name":"run_audit","arguments":"{}"}}""";

    [Fact]
    public void Tool_calls_and_their_results_stay_together_even_without_text()
    {
        var messages = Parse($$"""
            {"messages":[
              {"role":"user","content":"Check my site"},
              {"role":"assistant","content":"","tool_calls":[{{Call}}]},
              {"role":"tool","tool_call_id":"a1","content":""},
              {"role":"assistant","content":"","tool_calls":[]}
            ]}
            """).Messages;

        Assert.True(OpenAiCompatController.TryReadTurns(messages, out var turns, out _));
        Assert.Equal(["user", "assistant", "tool"], turns.Select(t => t.Role));
        Assert.Equal("run_audit", turns[1].ToolCalls!.Value[0].GetProperty("function").GetProperty("name").GetString());
        Assert.Equal("a1", turns[2].ToolCallId);
        Assert.Contains("messages[0].tool_calls", Problem("""[{"role":"assistant","tool_calls":[{"id":"a1"}]}]"""));
    }

    [Theory]
    [InlineData("{}", null, null)]
    [InlineData("""{"tools":[],"tool_choice":"required"}""", null, null)]
    [InlineData($$"""{"tools":[{{Audit}},{{Search}}]}""", null, "run_audit,search")]
    [InlineData($$"""{"tools":[{{Audit}},{{Search}}],"tool_choice":"none"}""", "none", "run_audit,search")]
    [InlineData($$"""{"tools":[{{Audit}},{{Search}}],"tool_choice":{{Search}}}""", "required", "search")]
    public void Tools_are_read(string json, string? choice, string? names)
    {
        var request = Parse(json);

        Assert.True(OpenAiCompatController.TryReadTools(request.Tools, request.ToolChoice, out var offered, out _));
        Assert.Equal(choice, offered.Choice);
        Assert.Equal(names, offered.Tools is { } tools
            ? string.Join(',', tools.EnumerateArray().Select(t => t.GetProperty("function").GetProperty("name").GetString()))
            : null);
    }

    [Theory]
    [InlineData("""{"tools":{}}""", "tools ")]
    [InlineData("""{"tools":[{"type":"function"}]}""", "tools ")]
    [InlineData($$"""{"tools":[{{Audit}}],"tool_choice":"always"}""", "tool_choice ")]
    [InlineData($$"""{"tools":[{{Audit}}],"tool_choice":{{Search}}}""", "tool_choice ")]
    public void Bad_tools_get_a_clear_answer(string json, string expected)
    {
        var request = Parse(json);

        Assert.False(OpenAiCompatController.TryReadTools(request.Tools, request.ToolChoice, out _, out var problem));
        Assert.StartsWith(expected, problem);
    }

    [Theory]
    [InlineData("{}", true, false)]
    [InlineData("""{"response_format":{"type":"text"}}""", true, false)]
    [InlineData("""{"response_format":{"type":"json_object"}}""", true, true)]
    [InlineData("""{"response_format":{"type":"json_schema","json_schema":{"schema":{"type":"object"}}}}""", true, true)]
    [InlineData("""{"response_format":{"type":"xml"}}""", false, false)]
    [InlineData("""{"response_format":"json"}""", false, false)]
    public void The_answer_format_is_checked(string json, bool valid, bool passedOn)
    {
        Assert.Equal(valid, OpenAiCompatController.TryReadFormat(Parse(json).ResponseFormat, out var format, out var problem));
        Assert.Equal(valid, problem is null);
        Assert.Equal(passedOn, format is not null);
    }

    [Fact]
    public async Task Tool_calls_are_streamed_on()
    {
        var (outcome, events) = await StreamAsync(FakeLlama.Stream(
            """{"choices":[{"index":0,"delta":{"tool_calls":[""" + Call + """]}}]}""",
            FakeLlama.Finish("tool_calls"), FakeLlama.Usage));

        Assert.Equal(200, outcome!.StatusCode);
        var call = JsonDocument.Parse(events[1]).RootElement.GetProperty("choices")[0].GetProperty("delta").GetProperty("tool_calls")[0];
        Assert.Equal("a1", call.GetProperty("id").GetString());
        Assert.Equal("run_audit", call.GetProperty("function").GetProperty("name").GetString());
        Assert.Contains("\"finish_reason\":\"tool_calls\"", events[2]);
    }

    [Theory]
    [InlineData("""{"temperature":2.5}""", "temperature")]
    [InlineData("""{"temperature":-0.1}""", "temperature")]
    [InlineData("""{"max_tokens":0}""", "max_tokens")]
    [InlineData("""{"max_completion_tokens":-5}""", "max_completion_tokens")]
    [InlineData("""{"temperature":0,"max_tokens":1}""", null)]
    [InlineData("""{"temperature":2}""", null)]
    [InlineData("{}", null)]
    public void Numbers_are_checked(string json, string? expected)
    {
        Assert.Equal(expected is null, OpenAiCompatController.AreNumbersValid(Parse(json), out var problem));
        if (expected is not null)
            Assert.StartsWith(expected + " ", problem);
    }

    [Fact]
    public void An_overflow_is_400_with_the_openai_code()
    {
        var error = Error(new LlamaException(400, FakeLlama.OverflowBody), expectedStatus: 400);

        Assert.Equal("context_length_exceeded", error.GetProperty("code").GetString());
        Assert.Equal("invalid_request_error", error.GetProperty("type").GetString());
        Assert.DoesNotContain("{", error.GetProperty("message").GetString());
    }

    [Fact]
    public void Other_failures_are_502()
    {
        Assert.Equal("upstream_error", Error(new HttpRequestException("refused"), 502).GetProperty("type").GetString());
        Assert.Equal("upstream_error", Error(new LlamaException(500, "crash"), 502).GetProperty("type").GetString());
    }

    [Fact]
    public void A_request_llama_server_refuses_is_400() =>
        Assert.Equal("invalid_request_error", Error(new LlamaException(400, """{"error":{"message":"bad schema"}}"""), 400).GetProperty("type").GetString());

    private static JsonElement Error(Exception exception, int expectedStatus)
    {
        var (statusCode, error) = OpenAiCompatController.Describe(exception);
        Assert.Equal(expectedStatus, statusCode);
        return JsonSerializer.SerializeToElement(error, Web).GetProperty("error");
    }

    private static async Task<(OpenAiCompatController.StreamOutcome? Outcome, List<string> Events)> StreamAsync(
        HttpResponseMessage llama, bool includeUsage = false, CancellationToken ct = default)
    {
        var response = FakeResponse.Create();
        await using var chunks = FakeLlama.Client(() => llama).StreamAsync(Request, ct).GetAsyncEnumerator(ct);
        var more = await chunks.MoveNextAsync();
        var outcome = await OpenAiCompatController.RelayAsync(
            chunks, more, Request, includeUsage, response, NullLogger.Instance, ct);
        return (outcome, response.Events());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_usage_chunk_is_sent_only_on_request(bool includeUsage)
    {
        var (outcome, events) = await StreamAsync(
            FakeLlama.Stream(FakeLlama.Text("Hi"), FakeLlama.Finish("length"), FakeLlama.Usage), includeUsage);

        Assert.Equal(new OpenAiCompatController.StreamOutcome(200, 11, 7), outcome);
        Assert.Equal("[DONE]", events[^1]);
        Assert.Equal(includeUsage ? 5 : 4, events.Count);

        var finish = JsonDocument.Parse(events[2]).RootElement;
        Assert.Equal("tiny", finish.GetProperty("model").GetString());
        Assert.Equal("length", finish.GetProperty("choices")[0].GetProperty("finish_reason").GetString());

        if (includeUsage)
        {
            var last = JsonDocument.Parse(events[3]).RootElement;
            Assert.Equal(0, last.GetProperty("choices").GetArrayLength());
            Assert.Equal(18, last.GetProperty("usage").GetProperty("total_tokens").GetInt32());
        }
    }

    [Fact]
    public async Task A_stream_that_breaks_ends_with_an_error_and_is_not_a_success()
    {
        var (outcome, events) = await StreamAsync(FakeLlama.Stream(() => throw new IOException("reset"), FakeLlama.Text("Half")));

        Assert.Equal(502, outcome!.StatusCode);
        Assert.Contains("\"error\":{", events[^2]);
        Assert.Equal("[DONE]", events[^1]);
    }

    [Fact]
    public async Task A_stream_stops_quietly_when_the_client_left()
    {
        using var client = new CancellationTokenSource();

        var (outcome, events) = await StreamAsync(FakeLlama.Stream(client.Cancel, FakeLlama.Text("Half")), ct: client.Token);

        Assert.Null(outcome);
        Assert.Equal(2, events.Count);
    }
}
