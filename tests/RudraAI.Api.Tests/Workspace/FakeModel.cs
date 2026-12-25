using System.Net;
using System.Text;
using System.Text.Json;

namespace RudraAI.Api.Tests.Workspace;

/// <summary>Plays llama-server: answers each request with the next scripted reply.</summary>
internal sealed class FakeModel : HttpMessageHandler
{
    public sealed record Call(string System, string User, int MaxTokens);

    private readonly Queue<Func<HttpResponseMessage>> _replies = new();

    public List<Call> Calls { get; } = [];

    public FakeModel Says(string text, string? finish = "stop")
    {
        _replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Stream(text, finish), Encoding.UTF8) });
        return this;
    }

    /// <summary>The reply stops at the output limit.</summary>
    public FakeModel IsCutOffAfter(string text) => Says(text, "length");

    /// <summary>The connection ends before the reply does, as when llama-server is stopped.</summary>
    public FakeModel BreaksOffAfter(string text)
    {
        _replies.Enqueue(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(Stream(text, null).Replace("data: [DONE]\n\n", ""), Encoding.UTF8)
        });
        return this;
    }

    public FakeModel Does(Action action, string text)
    {
        Says(text);
        var reply = _replies.ToArray()[^1];
        Replace(() =>
        {
            action();
            return reply();
        });
        return this;
    }

    public FakeModel Throws(Func<Exception> error)
    {
        _replies.Enqueue(() => throw error());
        return this;
    }

    private void Replace(Func<HttpResponseMessage> last)
    {
        var all = _replies.ToArray()[..^1];
        _replies.Clear();
        foreach (var reply in all)
            _replies.Enqueue(reply);
        _replies.Enqueue(last);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
        var messages = body.RootElement.GetProperty("messages");
        Calls.Add(new Call(
            messages[0].GetProperty("content").GetString()!,
            messages[1].GetProperty("content").GetString()!,
            body.RootElement.GetProperty("max_tokens").GetInt32()));

        if (_replies.Count == 0)
            throw new InvalidOperationException("The test has no more replies. Last prompt:\n" + Calls[^1].User);
        return _replies.Dequeue()();
    }

    private static string Stream(string text, string? finish)
    {
        var builder = new StringBuilder();
        void Send(object chunk) => builder.Append("data: ").Append(JsonSerializer.Serialize(chunk)).Append("\n\n");

        foreach (var part in text.Chunk(400))
            Send(new { choices = new[] { new { delta = new { content = new string(part) } } } });
        if (finish is not null)
            Send(new { choices = new[] { new { delta = new { }, finish_reason = finish } } });
        Send(new { choices = Array.Empty<object>(), usage = new { prompt_tokens = 100, completion_tokens = 10 } });
        builder.Append("data: [DONE]\n\n");
        return builder.ToString();
    }
}
