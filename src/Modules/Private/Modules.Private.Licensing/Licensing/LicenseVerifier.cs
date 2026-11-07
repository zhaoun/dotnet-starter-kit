using System.Security.Cryptography;
using FSH.Modules.Private.Licensing.Contracts.Dtos;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Private.Licensing;

/// <summary>
/// Verifies a license document: structure, pinned algorithm, signature over the canonical payload bytes,
/// key identity, deployment binding and then the dates. Completely offline and CPU-only — it opens no
/// socket and reads nothing but the string it is handed.
///
/// <para>
/// Order matters and is deliberate: the checks an attacker would have to falsify come first, so an
/// unsigned document never gets to influence state even if its dates and deployment id happen to look
/// right. Dates are evaluated last and can only ever downgrade <c>Valid</c> to a gated state, never
/// raise a rejected document.
/// </para>
/// </summary>
public sealed class LicenseVerifier(
    ILicenseSigningKeyProvider keyProvider,
    TimeProvider timeProvider,
    ILogger<LicenseVerifier> logger)
{
    /// <summary>
    /// Verifies <paramref name="documentJson"/> against the compiled keys, bound to
    /// <paramref name="expectedDeploymentId"/>. Never throws for hostile input: every failure mode
    /// becomes an explicit <see cref="LicenseVerificationResult"/>.
    /// </summary>
    public LicenseVerificationResult Verify(string? documentJson, string expectedDeploymentId)
    {
        ArgumentNullException.ThrowIfNull(keyProvider);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedDeploymentId);

        if (string.IsNullOrWhiteSpace(documentJson))
        {
            return new LicenseVerificationResult(LicenseState.Missing, "no-license-document", null, null);
        }

        if (!LicenseJson.TryRead(documentJson, out var parts, out var structureError))
        {
            return Malformed(structureError ?? "document-unreadable");
        }

        var signedBytes = LicenseJson.GetCanonicalPayloadBytes(parts!.Payload);

        if (!TryVerifySignature(parts, signedBytes, out var signatureFailure))
        {
            return new LicenseVerificationResult(
                signatureFailure!.Value.State, signatureFailure.Value.Reason, null, parts.KeyId);
        }

        if (!LicenseJson.TryReadPayload(signedBytes, out var payload, out var payloadError))
        {
            return Malformed(payloadError ?? "payload-unreadable");
        }

        // Binding check: a license the vendor signed for another customer must not work here, and must
        // say so — reporting it as "signature-mismatch" would send the operator chasing a corrupt file.
        if (!string.Equals(payload!.DeploymentId, expectedDeploymentId, StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning(
                "License {LicenseId} is bound to deployment {LicensedDeploymentId}, not this installation's {DeploymentId}.",
                payload.LicenseId, payload.DeploymentId, expectedDeploymentId);

            return new LicenseVerificationResult(LicenseState.WrongDeployment, "deployment-mismatch", payload, parts.KeyId);
        }

        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;

        // A document that lost its "Z" is read as UTC rather than local time: the license clock must not
        // depend on the machine's timezone, and the vendor contract says UTC with an explicit offset.
        if (payload.NotBeforeUtc is not null && nowUtc < AsUtc(payload.NotBeforeUtc.Value))
        {
            return new LicenseVerificationResult(LicenseState.NotYetValid, "not-before", payload, parts.KeyId);
        }

        if (payload.HardExpiresUtc is not null && nowUtc > AsUtc(payload.HardExpiresUtc.Value))
        {
            return new LicenseVerificationResult(LicenseState.HardExpired, "hard-expired", payload, parts.KeyId);
        }

        return new LicenseVerificationResult(LicenseState.Valid, "valid", payload, parts.KeyId);
    }

    private static DateTime AsUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    /// <summary>
    /// RSA-PSS/SHA-256 verification under the key the document names. A bad signature, an unknown key and
    /// a key this build cannot load are three distinct outcomes precisely so the operator gets three
    /// distinct instructions (re-download / wrong build / rebuild).
    /// </summary>
    private bool TryVerifySignature(
        LicenseDocumentParts parts,
        byte[] signedBytes,
        out (LicenseState State, string Reason)? failure)
    {
        failure = null;

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(parts.Signature);
        }
        catch (FormatException)
        {
            failure = (LicenseState.Malformed, "signature-not-base64");
            return false;
        }

        RSA? key;
        try
        {
            key = keyProvider.CreatePublicKey(parts.KeyId);
        }
        catch (CryptographicException)
        {
            failure = (LicenseState.UnknownKey, "key-unloadable");
            return false;
        }

        if (key is null)
        {
            logger.LogWarning("License names unknown key id {KeyId}; no compiled public key matches it.", parts.KeyId);
            failure = (LicenseState.UnknownKey, "unknown-key");
            return false;
        }

        using (key)
        {
            bool verified;
            try
            {
                verified = key.VerifyData(signedBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
            }
            catch (CryptographicException ex)
            {
                // RSA-PSS throws on a signature of the wrong length instead of returning false; both
                // mean "this is not our signature", and neither may escape as an unhandled error.
                logger.LogWarning(ex, "License signature verification failed structurally for key {KeyId}.", parts.KeyId);
                failure = (LicenseState.InvalidSignature, "signature-mismatch");
                return false;
            }

            if (!verified)
            {
                logger.LogWarning("License signature does not match the payload for key {KeyId}.", parts.KeyId);
                failure = (LicenseState.InvalidSignature, "signature-mismatch");
                return false;
            }
        }

        return true;
    }

    private LicenseVerificationResult Malformed(string reason)
    {
        logger.LogWarning("License document rejected as malformed: {Reason}.", reason);
        return new LicenseVerificationResult(LicenseState.Malformed, reason, null, null);
    }
}
