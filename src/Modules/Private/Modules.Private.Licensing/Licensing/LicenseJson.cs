using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FSH.Modules.Private.Licensing;

/// <summary>
/// The ONE place that turns JSON text into the bytes the signature is checked over.
///
/// <para>
/// <strong>Canonicalization rule (what the vendor's signing tool must produce).</strong> The signature
/// covers the UTF-8 bytes of the <c>payload</c> member re-serialized by
/// <see cref="JsonNode.ToJsonString(JsonSerializerOptions)"/> with <see cref="CanonicalOptions"/>, i.e.:
/// </para>
/// <list type="bullet">
///   <item><description>compact — no insignificant whitespace anywhere (no indentation, no space after <c>:</c> or <c>,</c>);</description></item>
///   <item><description>members in the order the document declares them (this module preserves order — a
///   signer that emits a different order than the delivered document must emit the delivered document in
///   the order it signed);</description></item>
///   <item><description>lowerCamelCase member names exactly as in the table below, no duplicate members;</description></item>
///   <item><description>strings escaped with <see cref="JavaScriptEncoder.UnsafeRelaxedJsonEscaping"/>, which in practice means
///   payload strings must stay ASCII and contain none of <c>"</c> or <c>\</c> — ids are GUIDs, editions and module
///   keys are slugs. Anything needing a backslash escape is a contract violation and will fail to verify;</description></item>
///   <item><description>numbers without a leading <c>+</c>, exponent or trailing <c>.0</c> (<c>seats</c> is an integer);</description></item>
///   <item><description>dates as ISO-8601 UTC strings ending in <c>Z</c>, kept verbatim as JSON strings — they are
///   never re-formatted by this module, so the literal the vendor wrote is the literal that was signed.</description></item>
/// </list>
/// <para>
/// The practical recipe for the vendor tool: serialize the payload once with
/// <c>System.Text.Json</c> (<c>WriteIndented = false</c>, camelCase, relaxed encoder), sign those bytes,
/// then embed the very same text as the document's <c>payload</c>. If the delivered document is
/// pretty-printed anyway, verification still succeeds because this module strips insignificant
/// whitespace before verifying — which is precisely why the rule is stated as a re-serialization rather
/// than as "the bytes inside the file".
/// </para>
/// <para>
/// Payload members: <c>licenseId</c>, <c>deploymentId</c>, <c>edition</c>, <c>modules[]</c>, <c>seats</c>,
/// <c>issuedUtc</c>, optional <c>notBeforeUtc</c>, optional <c>hardExpiresUtc</c>, <c>supportEndsUtc</c>,
/// <c>updatesEndsUtc</c>. Unknown members are tolerated (forward compatibility) but are covered by the
/// signature, so a document edited after signing never verifies.
/// </para>
/// </summary>
internal static class LicenseJson
{
    /// <summary>The only accepted value of the document's <c>alg</c> member.</summary>
    internal const string SignatureAlgorithm = "RSA-PSS-SHA256";

    /// <summary>
    /// Options used to produce the signed bytes. Cached and immutable: <see cref="JsonSerializerOptions"/>
    /// is thread-safe once frozen, and two different instances would silently mean two different
    /// canonical forms.
    /// </summary>
    internal static readonly JsonSerializerOptions CanonicalOptions = new(JsonSerializerDefaults.General)
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Options used to read the payload model out of the canonical bytes.</summary>
    internal static readonly JsonSerializerOptions PayloadOptions = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow
    };

    /// <summary>
    /// Splits a license document into its members, reporting the first structural problem as a short
    /// machine-readable reason instead of throwing.
    /// </summary>
    internal static bool TryRead(string? documentJson, out LicenseDocumentParts? parts, out string? error)
    {
        parts = null;
        error = null;

        if (string.IsNullOrWhiteSpace(documentJson))
        {
            error = "document-empty";
            return false;
        }

        JsonNode? root;
        try
        {
            // Default document options on purpose: comments and trailing commas are not legal JSON, and
            // accepting them here would mean accepting a payload whose bytes no signer can reproduce.
            root = JsonNode.Parse(documentJson);
        }
        catch (JsonException)
        {
            error = "document-not-json";
            return false;
        }

        if (root is not JsonObject document)
        {
            error = "document-not-object";
            return false;
        }

        if (document["payload"] is not JsonObject payload)
        {
            error = "document-missing-payload";
            return false;
        }

        var keyId = ReadText(document, "keyId");
        if (keyId is null)
        {
            error = "document-missing-key-id";
            return false;
        }

        var algorithm = ReadText(document, "alg");
        if (algorithm is null)
        {
            error = "document-missing-alg";
            return false;
        }

        var signature = ReadText(document, "signature");
        if (signature is null)
        {
            error = "document-missing-signature";
            return false;
        }

        // The alg is pinned so a document claiming "none", or an RSA-PSS document replayed against an
        // RSASSA-PKCS1-v1_5 verification path, is refused before any key material is touched.
        if (!string.Equals(algorithm, SignatureAlgorithm, StringComparison.Ordinal))
        {
            error = "document-unsupported-alg";
            return false;
        }

        parts = new LicenseDocumentParts(payload, keyId, algorithm, signature);
        return true;
    }

    /// <summary>The exact bytes the signature is verified over. See the class remarks for the contract.</summary>
    internal static byte[] GetCanonicalPayloadBytes(JsonObject payload) =>
        Encoding.UTF8.GetBytes(payload.ToJsonString(CanonicalOptions));

    /// <summary>
    /// Reads the payload model from the canonical bytes, so the values reported to the operator are the
    /// values that were signed — never a second, independently-parsed copy of the document.
    /// </summary>
    internal static bool TryReadPayload(byte[] canonicalBytes, out LicensePayload? payload, out string? error)
    {
        payload = null;
        error = null;

        try
        {
            var candidate = JsonSerializer.Deserialize<LicensePayload>(canonicalBytes, PayloadOptions);
            if (candidate is null)
            {
                error = "payload-null";
                return false;
            }

            var validationError = candidate.Validate();
            if (validationError is not null)
            {
                error = validationError;
                return false;
            }

            payload = candidate;
            return true;
        }
        catch (JsonException)
        {
            error = "payload-shape";
            return false;
        }
    }

    /// <summary>
    /// Produces the canonical text for a payload — the form the vendor tool signs. Used by tests to build
    /// fixtures, and by the vendor-facing docs; production code only ever reads documents.
    /// </summary>
    internal static string GetCanonicalPayloadText(LicensePayload payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        return JsonSerializer.SerializeToNode(payload, PayloadOptions)?.ToJsonString(CanonicalOptions)
            ?? throw new InvalidOperationException("Payload serialization produced no JSON node.");
    }

    /// <summary>
    /// Reads a required text member, or null when it is absent, not a string, or blank. The kind is
    /// checked before the value is asked for, so a document carrying <c>"keyId": 12</c> reports as
    /// malformed instead of throwing inside <see cref="JsonValue"/>.
    /// </summary>
    private static string? ReadText(JsonObject document, string name)
    {
        if (document[name] is not { } member || member.GetValueKind() != JsonValueKind.String)
        {
            return null;
        }

        var value = member.GetValue<string>();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}

/// <summary>The verified-shape members of a license document, before the signature is checked.</summary>
/// <param name="Payload">The signed member whose canonical bytes the signature covers.</param>
/// <param name="KeyId">Which compiled public key to verify with.</param>
/// <param name="Algorithm">Must be <see cref="LicenseJson.SignatureAlgorithm"/>; already checked by the reader.</param>
/// <param name="Signature">Base-64 of the raw RSA-PSS signature.</param>
internal sealed record LicenseDocumentParts(JsonObject Payload, string KeyId, string Algorithm, string Signature);
