namespace RudraAI.Api.Entities;

/// <summary>One row per inference request, used by the dashboard and rate limiting.</summary>
public class UsageLog
{
    public long Id { get; set; }

    public Guid? UserId { get; set; }
    public User? User { get; set; }
    public Guid? ApiKeyId { get; set; }
    public ApiKey? ApiKey { get; set; }
    public Guid? ModelId { get; set; }
    public ModelRecord? Model { get; set; }

    public string Endpoint { get; set; } = string.Empty;
    public int StatusCode { get; set; } = 200;
    public int PromptTokens { get; set; }
    public int CompletionTokens { get; set; }
    public int TotalTokens { get; set; }
    public int DurationMs { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
