using FSH.Modules.Ai.Services;
using Microsoft.AspNetCore.DataProtection;

namespace Ai.Tests.Services;

/// <summary>
/// A tenant's provider key has to be stored encrypted at rest yet stay recoverable, because it is
/// handed to the provider on every call — a one-way hash would make the module unusable. These tests
/// pin both halves of that, plus the fact that the ciphertext is not deterministic (so two tenants
/// storing the same key do not produce an identical column, which would be a comparison oracle).
/// </summary>
public sealed class AiSecretProtectorTests
{
    private static AiSecretProtector CreateProtector() =>
        new(new EphemeralDataProtectionProvider());

    [Fact]
    public void Protect_Should_Not_Return_Plaintext()
    {
        AiSecretProtector protector = CreateProtector();
        const string secret = "sk-tenant-provider-key-123";

        string? protectedValue = protector.Protect(secret);

        protectedValue.ShouldNotBeNull();
        protectedValue.ShouldNotBe(secret, "the key must not sit in configuration or a column as plaintext");
        protectedValue.ShouldNotContain(secret);
    }

    [Fact]
    public void Unprotect_Should_RoundTrip_To_Original_Secret()
    {
        AiSecretProtector protector = CreateProtector();
        const string secret = "sk-round-trip-7f3a";

        protector.Unprotect(protector.Protect(secret)).ShouldBe(secret);
    }

    [Fact]
    public void Protect_Should_Produce_Different_Ciphertext_Each_Call()
    {
        AiSecretProtector protector = CreateProtector();
        const string secret = "sk-same-key-twice";

        protector.Protect(secret).ShouldNotBe(protector.Protect(secret));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Protect_And_Unprotect_Should_Pass_Through_NullOrEmpty(string? value)
    {
        AiSecretProtector protector = CreateProtector();

        protector.Protect(value).ShouldBeNull();
        protector.Unprotect(value).ShouldBeNull();
    }
}
