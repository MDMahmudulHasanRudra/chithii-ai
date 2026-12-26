using RudraAI.Api.Controllers;
using RudraAI.Api.Services;

namespace RudraAI.Api.Tests.Platform;

public class ValidationTests
{
    private static readonly UpdateSettingsRequest Valid = new(
        ContextSize: 8192, GpuLayers: 0, Threads: 1, Temperature: 0.7, MaxTokens: 1024,
        EnableThinking: false, SystemPrompt: "", ResponseLanguage: null);

    [Fact]
    public void Settings_at_the_limits_are_accepted()
    {
        Assert.Null(SettingsController.Validate(Valid));
        Assert.Null(SettingsController.Validate(Valid with
        {
            GpuLayers = 999,
            Threads = 256,
            MaxTokens = 8191,
            SystemPrompt = new string('x', 8000),
            ResponseLanguage = AppSettings.MatchUser
        }));
        Assert.Null(SettingsController.Validate(Valid with { ResponseLanguage = AppSettings.EnglishFirst }));
    }

    public static TheoryData<UpdateSettingsRequest, string> Invalid => new()
    {
        { Valid with { Threads = -1 }, "Threads" },
        { Valid with { Threads = 257 }, "Threads" },
        { Valid with { GpuLayers = -5 }, "GPU layers" },
        { Valid with { GpuLayers = 1000 }, "GPU layers" },
        { Valid with { Temperature = double.NaN }, "Temperature" },
        { Valid with { MaxTokens = 8192 }, "Max tokens" },
        { Valid with { SystemPrompt = null }, "System prompt" },
        { Valid with { SystemPrompt = new string('x', 8001) }, "System prompt" },
        { Valid with { ResponseLanguage = "bn" }, "Response language" }
    };

    [Theory]
    [MemberData(nameof(Invalid), DisableDiscoveryEnumeration = true)]
    public void Settings_outside_the_limits_are_refused(UpdateSettingsRequest request, string field) =>
        Assert.StartsWith(field, SettingsController.Validate(request));

    [Theory]
    [InlineData(null, false)]
    [InlineData("  ", false)]
    [InlineData("Phone app", true)]
    public void An_api_key_needs_a_name(string? name, bool ok) =>
        Assert.Equal(ok, ApiKeysController.ValidateName(name) is null);

    [Fact]
    public void An_api_key_name_must_fit_the_database_column()
    {
        Assert.Null(ApiKeysController.ValidateName(new string('x', 100) + " "));
        Assert.NotNull(ApiKeysController.ValidateName(new string('x', 101)));
    }
}
