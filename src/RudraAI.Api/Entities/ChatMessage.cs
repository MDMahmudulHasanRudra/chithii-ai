namespace RudraAI.Api.Entities;

public enum MessageRole
{
    System,
    User,
    Assistant,
    Tool
}

public class ChatMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid SessionId { get; set; }
    public ChatSession? Session { get; set; }

    public MessageRole Role { get; set; }

    /// <summary>Visible answer text.</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>
    /// Qwen3-family models emit chain-of-thought into a separate channel; keep it
    /// here instead of mixing it into <see cref="Content"/>.
    /// </summary>
    public string? ReasoningContent { get; set; }

    public int? PromptTokens { get; set; }
    public int? CompletionTokens { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
