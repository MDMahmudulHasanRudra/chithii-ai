namespace RudraAI.Api.Entities;

/// <summary>
/// Registry entry for a GGUF file on disk. The <see cref="Slug"/> doubles as the
/// model id exposed through the OpenAI-compatible API and as llama-server's --alias.
/// </summary>
public class ModelRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Slug { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;

    public string? Quantization { get; set; }
    public long SizeBytes { get; set; }
    public int ContextLength { get; set; } = 2048;
    public int GpuLayers { get; set; }

    // Default generation settings used when a request does not override them.
    public double Temperature { get; set; } = 0.7;
    public int MaxTokens { get; set; } = 512;

    public bool IsEnabled { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastLoadedAt { get; set; }
}
