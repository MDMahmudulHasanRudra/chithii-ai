using RudraAI.Api.Services;

namespace RudraAI.Api.Tests;

public class PasswordHasherTests
{
    [Fact]
    public void Verify_accepts_the_right_password_and_rejects_others()
    {
        var stored = PasswordHasher.Hash("correct horse");

        Assert.True(PasswordHasher.Verify("correct horse", stored));
        Assert.False(PasswordHasher.Verify("wrong", stored));
        Assert.False(PasswordHasher.Verify("correct horse", "not-a-hash"));
    }
}
