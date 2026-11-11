namespace RudraAI.Api.Entities;

/// <summary>Free-form key/value settings editable from the admin UI.</summary>
public class SystemSetting
{
    public string Key { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
