using System.Security.Cryptography;
using System.Text;
using FSH.Modules.Private.Licensing;
using FSH.Modules.Private.Licensing.Contracts.Dtos;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace Private.Tests.Licensing;

/// <summary>
/// Guards the trust anchor that actually ships. The other licensing tests sign with a key they generate,
/// which proves the verification *logic*; these prove the *compiled key* is the vendor's, is loadable, and
/// is not silently permissive — the three ways a real delivery breaks while every logic test stays green.
/// </summary>
public sealed class CompiledTrustAnchorTests
{
    [Fact]
    public void CompiledAnchor_Should_LoadTheCurrentVendorKey()
    {
        using var key = new CompiledLicenseSigningKeyProvider().CreatePublicKey(LicensePublicKeys.CurrentKeyId);

        key.ShouldNotBeNull("the shipped build must carry a loadable trust anchor, or every license import fails closed");
        key.KeySize.ShouldBe(3072);
    }

    [Fact]
    public void CompiledAnchor_Should_ContainOnlyTheVendorKey()
    {
        // The invariant is not "the placeholder is gone" (a one-time migration fact that can never fail
        // again) but "no anchor exists whose private half is known to anyone else". A second entry added
        // to make local testing convenient would be exactly that hole, and it would load and verify
        // happily — so the check is on the whole key set, not on a name substring.
        LicensePublicKeys.ByKeyId.Keys.ShouldBe([LicensePublicKeys.CurrentKeyId], ignoreOrder: true);

        LicensePublicKeys.CurrentKeyId.ShouldBe("fsh-private-2026-11");
        LicensePublicKeys.ByKeyId.ShouldContainKey(LicensePublicKeys.CurrentKeyId);
    }

    [Fact]
    public void CompiledAnchor_Should_ReturnNullForAnUnknownKeyId()
    {
        new CompiledLicenseSigningKeyProvider()
            .CreatePublicKey("not-a-vendor-key")
            .ShouldBeNull();
    }

    [Fact]
    public void Verifier_Should_RejectADocumentSignedByAnyOtherKeyUnderTheVendorKeyId()
    {
        // The hostile case that matters: an attacker who knows the keyId (it is public, it travels in every
        // document) signs their own payload with their own key. The anchor must reject it on the signature,
        // not accept it because the id matched.
        using var attackerKey = RSA.Create(3072);
        var payloadText =
            """{"licenseId":"forged","deploymentId":"deployment-1","edition":"enterprise","modules":["identity"],"seats":9999,"issuedUtc":"2030-01-01T00:00:00Z","supportEndsUtc":"2031-01-01T00:00:00Z","updatesEndsUtc":"2031-01-01T00:00:00Z"}""";

        var signature = attackerKey.SignData(
            Encoding.UTF8.GetBytes(payloadText),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pss);

        var document =
            $"{{\"payload\":{payloadText},\"keyId\":\"{LicensePublicKeys.CurrentKeyId}\",\"alg\":\"{LicenseJson.SignatureAlgorithm}\",\"signature\":\"{Convert.ToBase64String(signature)}\"}}";

        var result = new LicenseVerifier(
                new CompiledLicenseSigningKeyProvider(),
                new FixedTimeProvider(new DateTimeOffset(2030, 6, 1, 0, 0, 0, TimeSpan.Zero)),
                NullLogger<LicenseVerifier>.Instance)
            .Verify(document, "deployment-1");

        result.State.ShouldBe(LicenseState.InvalidSignature);
        result.Payload.ShouldBeNull();
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private readonly DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
