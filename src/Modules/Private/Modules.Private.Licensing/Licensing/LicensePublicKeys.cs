using System.Security.Cryptography;

namespace FSH.Modules.Private.Licensing;

/// <summary>
/// The trust anchors of the offline license check: the vendor's RSA public keys, compiled into
/// <em>this</em> assembly. The private signing key and the signing tool live vendor-side and are not in
/// this repository — by design there is nothing here that can mint a license.
///
/// <para>
/// Rotation is a dictionary entry: <c>keyId</c> in the document selects the key, so a new vendor key is
/// added here and the old one kept until every deployed installation has been re-licensed. Removing an
/// entry revokes the ability to verify documents signed with it (already-installed documents stop
/// working, so retire a key only after its licenses expire).
/// </para>
///
/// <para>
/// <strong>The entry below is the vendor's production trust anchor.</strong> It is a public key, so it is
/// not a secret and cannot sign anything; its private half is held offline by the vendor and is never in
/// this repository, which is what makes "a fresh clone can verify but never mint" true. Issuing a license
/// therefore requires the vendor's signing tool and that offline key — nothing in a customer artifact can
/// produce a document this assembly accepts.
/// </para>
/// <para>
/// If this entry is ever wrong or missing, the failure is closed, not open: the gate reports
/// <c>unknown-key</c> / <c>signature-mismatch</c> and refuses the request. That is deliberate — a broken
/// trust anchor must never degrade into admitting an unsigned document.
/// </para>
/// </summary>
internal static class LicensePublicKeys
{
    /// <summary>
    /// keyId → public key in PEM (SubjectPublicKeyInfo) form. Read lazily and frozen: an invalid PEM here
    /// must degrade to "this key cannot be loaded", never to a startup crash of the whole host.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> ByKeyId { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [CurrentKeyId] = CurrentPublicKeyPem
    };

    /// <summary>
    /// keyId the vendor signs with today. It travels inside every document, so rotation is additive: add
    /// the new key under a new id, keep this one until every installation holding a document signed by it
    /// has been re-licensed, then remove it.
    /// </summary>
    internal const string CurrentKeyId = "fsh-private-2026-11";

    private const string CurrentPublicKeyPem =
        """
        -----BEGIN PUBLIC KEY-----
        MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEA4w1qZ4EHMjgdCtvAYCi5
        CpfiMZ+Oq0XHiLZtsR647/UNOYUEiL7GlmLs1G+O9lqx7drFqlemFv+lEEspbsEJ
        MX34wDDFe+pRht6lzgtJxgZbKUmvELWPZV52XdcHcJReGE+c7zCFhcPyCpwZgd5A
        oOiwQlCzriTZ2CDj8woZDfx72+GVGIkfyuUjjkfi8usi46PGrTcpuOErWBEx95Gx
        VU7flrRwvjWqQwQyHWIQKgcEvOuT8gDJ3FfX4U914O6WrAsZayfN+koy+iu39BkP
        vjyMpd3v7rY03m1MI6OGaBIx1gw9Bs84orAZaa4EEMX+gHtshg1HqyuU6cEQ0BHK
        WALj6VJ61Gv/8yX94ou2AaoQ25vmPEB0cILW0Rn1iTtxlDgsk3TXBVVD4lFHZSb+
        F+nZOaMHQuc+/TwIigrH2KSg6B8nDBfIf5ph4U8TlnV4WODBzcGhClVtS36ZDEbY
        Myfcn/4gC5YpTJWOOQaMhpLzu6IHlNhWWBxfIGc5Rz7tAgMBAAE=
        -----END PUBLIC KEY-----
        """;
}

/// <summary>
/// Resolves the public key a document names. An abstraction only so a test can hand the verifier a
/// throwaway key it generated itself — production wires
/// <see cref="CompiledLicenseSigningKeyProvider"/> and there is no knob, anywhere, that turns
/// verification off.
/// </summary>
public interface ILicenseSigningKeyProvider
{
    /// <summary>
    /// Creates a key instance for <paramref name="keyId"/>, or null when the id is not one of the
    /// compiled keys. The caller owns and disposes the returned object.
    /// </summary>
    RSA? CreatePublicKey(string keyId);
}

/// <summary>
/// The production provider: reads <see cref="LicensePublicKeys"/>, i.e. key material that shipped inside
/// the binary. Nothing external can add a key at runtime without a rebuild.
/// </summary>
public sealed class CompiledLicenseSigningKeyProvider : ILicenseSigningKeyProvider
{
    /// <inheritdoc />
    public RSA? CreatePublicKey(string keyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyId);

        if (!LicensePublicKeys.ByKeyId.TryGetValue(keyId, out var pem))
        {
            return null;
        }

        var rsa = RSA.Create();
        try
        {
            rsa.ImportFromPem(pem.AsSpan());
            return rsa;
        }
        catch (CryptographicException)
        {
            // A PEM this build cannot parse is a build defect, not an attacker input; dispose and report
            // "unknown key" so the gate stays closed rather than throwing through the pipeline.
            rsa.Dispose();
            return null;
        }
    }
}
