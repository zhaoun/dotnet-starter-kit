using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FSH.Modules.Private.Licensing;
using FSH.Modules.Private.Licensing.Contracts.Dtos;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace Private.Tests.Licensing;

/// <summary>
/// Round-trips documents through the SAME canonicalization code the verifier uses, signed by a key
/// generated in-process. That is the honest way to test an offline trust anchor: the test is the vendor,
/// and nothing here needs the vendor's real private key.
/// </summary>
public sealed class LicenseVerifierTests : IDisposable
{
    private const string KeyId = "test-key";
    private const string DeploymentId = "11111111-2222-3333-4444-555555555555";

    private readonly RSA _signingKey = RSA.Create(3072);
    private readonly TimeProvider _clock = new FixedTimeProvider(new DateTimeOffset(2030, 6, 1, 0, 0, 0, TimeSpan.Zero));

    public void Dispose() => _signingKey.Dispose();

    [Fact]
    public void Verify_Should_AcceptADocumentSignedForThisDeployment()
    {
        var result = Verify(Build(BuildPayload(DeploymentId)));

        result.State.ShouldBe(LicenseState.Valid);
        result.Payload!.DeploymentId.ShouldBe(DeploymentId);
        result.Payload.Edition.ShouldBe("enterprise");
    }

    [Fact]
    public void Verify_Should_RejectAPayloadEditedAfterSigning()
    {
        var document = Build(BuildPayload(DeploymentId, seats: 10));

        // The classic on-prem "upgrade": keep the signature, widen the entitlement.
        var tampered = document.Replace("\"seats\":10", "\"seats\":5000", StringComparison.Ordinal);
        tampered.ShouldNotBe(document);

        var result = Verify(tampered);

        result.State.ShouldBe(LicenseState.InvalidSignature);
        result.Payload.ShouldBeNull();
    }

    [Fact]
    public void Verify_Should_RejectADocumentSignedWithAnotherKey()
    {
        using var otherKey = RSA.Create(3072);
        var document = Build(BuildPayload(DeploymentId), signingKey: otherKey);

        Verify(document).State.ShouldBe(LicenseState.InvalidSignature);
    }

    [Fact]
    public void Verify_Should_ReportUnknownKeyRatherThanSignatureFailure()
    {
        var result = Verify(Build(BuildPayload(DeploymentId), keyId: "some-other-key"));

        result.State.ShouldBe(LicenseState.UnknownKey);
        result.Reason.ShouldNotBeNullOrWhiteSpace();
    }

    [Fact]
    public void Verify_Should_RejectALicenseIssuedForAnotherDeployment()
    {
        var result = Verify(Build(BuildPayload("99999999-8888-7777-6666-555555555555")));

        result.State.ShouldBe(LicenseState.WrongDeployment);

        // The payload is still handed back: knowing who a license was actually issued to is what lets an
        // operator tell "wrong file" from "wrong machine".
        result.Payload.ShouldNotBeNull();
    }

    [Theory]
    [InlineData("2031-01-01T00:00:00Z", null, LicenseState.NotYetValid)]
    [InlineData(null, "2029-01-01T00:00:00Z", LicenseState.HardExpired)]
    [InlineData(null, "2031-01-01T00:00:00Z", LicenseState.Valid)]
    [InlineData("2029-01-01T00:00:00Z", "2031-01-01T00:00:00Z", LicenseState.Valid)]
    public void Verify_Should_DowngradeValidToAGatedStateFromDatesOnly(
        string? notBefore, string? hardExpires, LicenseState expected)
    {
        var payload = BuildPayload(DeploymentId, notBeforeUtc: notBefore, hardExpiresUtc: hardExpires);

        Verify(Build(payload)).State.ShouldBe(expected);
    }

    [Fact]
    public void Verify_Should_KeepSupportAndUpdateDatesOutOfTheEnforcementDecision()
    {
        var payload = BuildPayload(DeploymentId, supportEndsUtc: "2029-01-01T00:00:00Z", updatesEndsUtc: "2029-01-01T00:00:00Z");

        var result = Verify(Build(payload));

        result.State.ShouldBe(LicenseState.Valid);
        result.Payload!.SupportEndsUtc.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Verify_Should_ReportMissingForAnAbsentDocument(string? document)
    {
        // Distinct from Malformed on purpose: "no license installed yet" and "the file you sent is not a
        // license" need different remediation, and the status payload is the operator's only view.
        var result = Verify(document);

        result.State.ShouldBe(LicenseState.Missing);
        result.Payload.ShouldBeNull();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"payload\":{}}")]
    [InlineData("{\"payload\":{},\"keyId\":\"k\",\"alg\":\"HS256\",\"signature\":\"x\"}")]
    public void Verify_Should_RejectHostileInputWithoutThrowing(string document)
    {
        var result = Verify(document);

        result.State.ShouldBe(LicenseState.Malformed);
        result.Payload.ShouldBeNull();
    }

    private static readonly JsonSerializerOptions PrettyOptions = new() { WriteIndented = true };

    [Fact]
    public void Verify_Should_NotBeAffectedByInsignificantWhitespace()
    {
        // A vendor may pretty-print the delivered document; the rule is re-serialization, not raw bytes.
        var compact = Build(BuildPayload(DeploymentId));
        var parsed = JsonNode.Parse(compact) ?? throw new InvalidOperationException("fixture must parse");
        var pretty = JsonSerializer.Serialize(parsed, PrettyOptions);

        Verify(pretty).State.ShouldBe(LicenseState.Valid);
    }

    private LicenseVerificationResult Verify(string? document) =>
        new LicenseVerifier(new SingleKeyProvider(_signingKey), _clock, NullLogger<LicenseVerifier>.Instance)
            .Verify(document, DeploymentId);

    private static string BuildPayload(
        string deploymentId,
        int seats = 10,
        string? notBeforeUtc = null,
        string? hardExpiresUtc = null,
        string supportEndsUtc = "2031-01-01T00:00:00Z",
        string updatesEndsUtc = "2031-01-01T00:00:00Z")
    {
        var members = new List<string>
        {
            "\"licenseId\":\"lic-0001\"",
            $"\"deploymentId\":\"{deploymentId}\"",
            "\"edition\":\"enterprise\"",
            "\"modules\":[\"identity\",\"files\",\"chat\"]",
            $"\"seats\":{seats}",
            "\"issuedUtc\":\"2030-01-01T00:00:00Z\"",
        };

        if (notBeforeUtc is not null)
        {
            members.Add($"\"notBeforeUtc\":\"{notBeforeUtc}\"");
        }

        if (hardExpiresUtc is not null)
        {
            members.Add($"\"hardExpiresUtc\":\"{hardExpiresUtc}\"");
        }

        members.Add($"\"supportEndsUtc\":\"{supportEndsUtc}\"");
        members.Add($"\"updatesEndsUtc\":\"{updatesEndsUtc}\"");

        return "{" + string.Join(",", members) + "}";
    }

    private string Build(string payloadJson, string keyId = KeyId, RSA? signingKey = null)
    {
        var key = signingKey ?? _signingKey;
        var signature = key.SignData(
            Encoding.UTF8.GetBytes(payloadJson),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pss);

        return $"{{\"payload\":{payloadJson},\"keyId\":\"{keyId}\",\"alg\":\"{LicenseJson.SignatureAlgorithm}\",\"signature\":\"{Convert.ToBase64String(signature)}\"}}";
    }

    private sealed class SingleKeyProvider(RSA publicKey) : ILicenseSigningKeyProvider
    {
        private readonly RSA _publicKey = publicKey;

        public RSA? CreatePublicKey(string keyId) =>
            keyId == KeyId ? RSA.Create(_publicKey.ExportParameters(includePrivateParameters: false)) : null;
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private readonly DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
