using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using RudraAI.Api.Controllers;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Chat;

public class ChatStreamTests
{
    private static readonly CompletionRequest Request = new() { Model = "tiny", Messages = [new("user", "Hello")] };

    private readonly HttpResponse _response = FakeResponse.Create();

    private Task<ChatController.ChatAnswer> RelayAsync(Func<HttpResponseMessage> llama, CancellationToken ct = default) =>
        ChatController.RelayAnswerAsync(FakeLlama.Client(llama), Request, _response, NullLogger.Instance, ct);

    private List<JsonElement> Events => _response.Events().Select(e => JsonDocument.Parse(e).RootElement).ToList();

    private List<string?> Types => Events.Select(e => e.GetProperty("type").GetString()).ToList();

    [Theory]
    [InlineData("stop")]
    [InlineData("length")]
    public async Task The_answer_says_how_it_ended(string reason)
    {
        var answer = await RelayAsync(() => FakeLlama.Stream(
            FakeLlama.Text("Hi"), FakeLlama.Text(" there"), FakeLlama.Finish(reason), FakeLlama.Usage));

        Assert.Equal(["delta", "delta"], Types);
        Assert.Equal(new ChatController.ChatAnswer("Hi there", "", 11, 7, reason, null, 200), answer);
    }

    [Fact]
    public async Task An_overflow_is_a_plain_error()
    {
        var answer = await RelayAsync(() => FakeLlama.Json(HttpStatusCode.BadRequest, FakeLlama.OverflowBody));

        Assert.StartsWith("This conversation is too long", answer.Error);
        Assert.Equal(400, answer.StatusCode);
        Assert.True(answer.IsEmpty);
    }

    [Fact]
    public async Task A_crash_in_the_middle_is_an_error_and_keeps_the_text()
    {
        var answer = await RelayAsync(() => FakeLlama.Stream(() => throw new IOException("reset"), FakeLlama.Text("Half")));

        Assert.Equal("Half", answer.Text);
        Assert.StartsWith("The model server stopped responding", answer.Error);
        Assert.Equal(502, answer.StatusCode);
    }

    [Fact]
    public async Task An_answer_without_an_end_or_without_text_is_an_error()
    {
        Assert.StartsWith("The model stopped", (await RelayAsync(() => FakeLlama.Stream(FakeLlama.Text("Half")))).Error);
        Assert.StartsWith("The model returned an empty", (await RelayAsync(() => FakeLlama.Stream(FakeLlama.Finish("stop")))).Error);
    }

    [Fact]
    public async Task Nothing_is_written_after_the_client_left_but_the_text_is_kept()
    {
        using var client = new CancellationTokenSource();

        var answer = await RelayAsync(() => FakeLlama.Stream(client.Cancel, FakeLlama.Text("Half")), client.Token);
        await ChatController.WriteLastEventAsync(_response, answer.Error, new { }, client.Token);

        Assert.Equal("Half", answer.Text);
        Assert.Null(answer.Error);
        Assert.Equal(["delta"], Types);
    }

    [Fact]
    public async Task The_last_event_is_done_or_error()
    {
        await ChatController.WriteLastEventAsync(_response, null, new { finishReason = "length", trimmed = true }, default);
        await ChatController.WriteLastEventAsync(_response, "Broken.", new { }, default);

        Assert.Equal(["done", "error"], Types);
        Assert.Equal("length", Events[0].GetProperty("payload").GetProperty("finishReason").GetString());
        Assert.Equal("Broken.", Events[1].GetProperty("text").GetString());
    }
}
