using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Chat;

/// <summary>Stands in for llama-server.</summary>
internal sealed class FakeLlama(Func<HttpResponseMessage> respond) : HttpMessageHandler
{
    public const string OverflowBody =
        """{"error":{"code":400,"message":"request (2261 tokens) exceeds the available context size (2048 tokens), try increasing it","type":"exceed_context_size_error","n_prompt_tokens":2261,"n_ctx":2048}}""";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(respond());

    public static LlamaClient Client(Func<HttpResponseMessage> respond) =>
        new(new HttpClient(new FakeLlama(respond)) { BaseAddress = new Uri("http://llama.test") });

    public static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Stream(params string[] events) => Stream(null, events);

    /// <param name="atEnd">Runs when all events were read, for example to throw.</param>
    public static HttpResponseMessage Stream(Action? atEnd, params string[] events) =>
        new(HttpStatusCode.OK)
        {
            Content = new StreamContent(new EventStream(string.Concat(events.Select(e => $"data: {e}\n\n")), atEnd))
        };

    public static string Text(string text) => $$$"""{"choices":[{"index":0,"delta":{"content":"{{{text}}}"}}]}""";

    public static string Finish(string reason) => $$"""{"choices":[{"index":0,"delta":{},"finish_reason":"{{reason}}"}]}""";

    public const string Usage = """{"choices":[],"usage":{"prompt_tokens":11,"completion_tokens":7}}""";

    private sealed class EventStream(string text, Action? atEnd) : MemoryStream(Encoding.UTF8.GetBytes(text))
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (Position == Length)
                atEnd?.Invoke();
            return base.ReadAsync(buffer, ct);
        }
    }
}

internal static class FakeResponse
{
    public static HttpResponse Create() => new DefaultHttpContext { Response = { Body = new MemoryStream() } }.Response;

    /// <summary>The data of every server-sent event that was written.</summary>
    public static List<string> Events(this HttpResponse response) =>
        Encoding.UTF8.GetString(((MemoryStream)response.Body).ToArray())
            .Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(e => e["data: ".Length..])
            .ToList();
}
