namespace RudraAI.Api.Options;

public sealed class InferenceOptions
{
    /// <summary>llama-server executable. Bare name works on Linux (PATH); Windows needs the full path.</summary>
    public string ServerBinary { get; set; } = "llama-server";
    public string ModelsDirectory { get; set; } = "/models";
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 8081;
    public int StartupTimeoutSeconds { get; set; } = 180;
    public bool AutoLoad { get; set; } = true;

    public string BaseUrl => $"http://{Host}:{Port}";
}
