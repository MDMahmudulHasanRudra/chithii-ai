namespace RudraAI.Api.Entities;

/// <summary>
/// A user-facing API key. Only the SHA-256 hash is stored; the plaintext key is
/// shown once at creation time.
/// </summary>
public class ApiKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid UserId { get; set; }
    public User? User { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>First characters of the key, safe to display in the UI (e.g. "rudra_ab12").</summary>
    public string KeyPrefix { get; set; } = string.Empty;
    public string KeyHash { get; set; } = string.Empty;

    public int? RateLimitPerMinute { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}
