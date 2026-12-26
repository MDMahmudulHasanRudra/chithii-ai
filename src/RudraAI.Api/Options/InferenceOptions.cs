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

    /// <summary>Context size until somebody saves another one on the Settings page.</summary>
    public int DefaultContextSize { get; set; } = 8192;

    /// <summary>Requests answered at the same time. Each one gets the full context size, so 2 needs more memory.</summary>
    public int Parallel { get; set; } = 1;

    /// <summary>Main memory for remembered prompts, in MiB. llama-server's own default is 8192; 0 turns it off.</summary>
    public int CacheRamMb { get; set; } = 512;

    public string BaseUrl => $"http://{Host}:{Port}";
}
