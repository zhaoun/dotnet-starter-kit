using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FSH.Modules.Private.Licensing;

namespace FSH.Licensing.Signer;

/// <summary>
/// Vendor-side license signer. It is NOT in <c>FSH.Private.slnx</c> and never ships to a customer.
///
/// It lives in this repository for exactly one reason: it canonicalizes and signs with the same internal
/// code <c>LicenseVerifier</c> checks with, so a signer/verifier mismatch — the failure mode that shows up
/// as a paying customer's license refusing to import — cannot be introduced by editing one side.
/// <see cref="Options"/> is a deliberately dumb <c>--name value</c> reader instead of a CLI framework:
/// this runs on one vendor workstation, and the fewer moving parts, the longer the signing path keeps
/// working after everyone who wrote it has moved on.
/// </summary>
internal static class Program
{
    private const string Usage =
        """
        usage:
          FSH.Licensing.Signer keygen --out-private <path> [--out-public <path>]
          FSH.Licensing.Signer sign --key <path> --key-id <id> --license-id <id> --deployment-id <guid> --edition <name>
                                    [--modules a,b,c] [--seats N] [--issued <utc>] [--not-before <utc>] [--hard-expires <utc>]
                                    --support-end <utc> --updates-end <utc> --out <path>
          FSH.Licensing.Signer verify --document <path> (--public-key <pem> | --key-source compiled) [--deployment-id <guid>]

        --key-source compiled verifies against the trust anchor compiled into the licensing module, i.e. it
        answers the question that actually matters before a delivery: "will the shipped build accept this
        document?" --public-key answers the narrower "is this document well-signed by that key".
        """;

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine(Usage);
            return 2;
        }

        var options = Options.Parse(args);

        return args[0] switch
        {
            "keygen" => await Keygen(options).ConfigureAwait(false),
            "sign" => await Sign(options).ConfigureAwait(false),
            "verify" => await Verify(options).ConfigureAwait(false),
            _ => Unknown(args[0]),
        };
    }

    private static int Unknown(string command)
    {
        Console.WriteLine($"Unknown command '{command}'.");
        Console.WriteLine(Usage);
        return 2;
    }

    private static async Task<int> Keygen(Options options)
    {
        using var rsa = RSA.Create(3072);

        await File.WriteAllTextAsync(
            options.Required("out-private"),
            rsa.ExportPkcs8PrivateKeyPem(),
            CancellationToken.None).ConfigureAwait(false);

        if (options.TryGetValue("out-public", out var publicPath))
        {
            await File.WriteAllTextAsync(publicPath, rsa.ExportSubjectPublicKeyInfoPem(), CancellationToken.None)
                .ConfigureAwait(false);
        }

        Console.WriteLine("Wrote an RSA-3072 PKCS#8 private key.");
        Console.WriteLine("Add the PUBLIC key to LicensePublicKeys.ByKeyId under a new keyId; retire nothing.");
        Console.WriteLine("Keep the private file offline: it is the only thing that can mint licenses.");
        return 0;
    }

    private static async Task<int> Sign(Options options)
    {
        using var rsa = RSA.Create();
        await ImportPemAsync(rsa, options.Required("key")).ConfigureAwait(false);

        var payload = new LicensePayload(
            LicenseId: options.Required("license-id"),
            DeploymentId: options.Required("deployment-id"),
            Edition: options.Required("edition"),
            Modules: options.TryGetValue("modules", out var modules)
                ? modules.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : [],
            Seats: options.TryGetValue("seats", out var seats)
                ? int.Parse(seats, CultureInfo.InvariantCulture)
                : 0,
            IssuedUtc: Parse(options.TryGetValue("issued", out var issued) ? issued : DateTimeOffset.UtcNow.ToString("u", CultureInfo.InvariantCulture)),
            NotBeforeUtc: options.TryGetValue("not-before", out var notBefore) ? Parse(notBefore) : null,
            HardExpiresUtc: options.TryGetValue("hard-expires", out var hardExpires) ? Parse(hardExpires) : null,
            SupportEndsUtc: Parse(options.Required("support-end")),
            UpdatesEndsUtc: Parse(options.Required("updates-end")));

        var error = payload.Validate();
        if (error is not null)
        {
            Console.WriteLine($"REFUSED: {error}");
            return 1;
        }

        // Exactly the text LicenseVerifier re-serializes and checks. Nothing here reorders or reformats it.
        var payloadText = LicenseJson.GetCanonicalPayloadText(payload);
        var signature = rsa.SignData(
            Encoding.UTF8.GetBytes(payloadText),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pss);

        var document =
            $"{{\"payload\":{payloadText},\"keyId\":\"{options.Required("key-id")}\",\"alg\":\"{LicenseJson.SignatureAlgorithm}\",\"signature\":\"{Convert.ToBase64String(signature)}\"}}";

        await File.WriteAllTextAsync(options.Required("out"), document, CancellationToken.None).ConfigureAwait(false);

        Console.WriteLine($"Signed: {payloadText}");
        Console.WriteLine($"-> {options.Required("out")}");
        Console.WriteLine("Deliver only this file; the customer's installation supplies its own deployment id.");
        return 0;
    }

    private static async Task<int> Verify(Options options)
    {
        var documentText = await File.ReadAllTextAsync(options.Required("document"), CancellationToken.None).ConfigureAwait(false);

        if (!LicenseJson.TryRead(documentText, out var parts, out var structureError))
        {
            Console.WriteLine($"MALFORMED: {structureError}");
            return 1;
        }

        // The key is resolved after the document is parsed, because the compiled-anchor path selects the
        // key by the keyId the document names — exactly what the product does at import time.
        using var rsa = await ResolveKeyAsync(options, parts!.KeyId).ConfigureAwait(false);
        if (rsa is null)
        {
            Console.WriteLine($"UNKNOWN KEY: no trust anchor for '{parts.KeyId}'. Pass --public-key <pem>, or --key-source compiled against a build that carries it.");
            return 1;
        }

        var signedBytes = LicenseJson.GetCanonicalPayloadBytes(parts.Payload);
        if (!rsa.VerifyData(
                signedBytes,
                Convert.FromBase64String(parts.Signature),
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pss))
        {
            Console.WriteLine("SIGNATURE MISMATCH");
            return 1;
        }

        if (!LicenseJson.TryReadPayload(signedBytes, out var payload, out var payloadError))
        {
            Console.WriteLine($"PAYLOAD INVALID: {payloadError}");
            return 1;
        }

        var expected = options.GetValue("deployment-id");
        if (expected is not null && !string.Equals(expected, payload!.DeploymentId, StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine($"WRONG DEPLOYMENT: the document is bound to {payload.DeploymentId}");
            return 1;
        }

        Console.WriteLine("OK");
        Console.WriteLine($"  keyId        {parts.KeyId}");
        Console.WriteLine($"  licenseId    {payload!.LicenseId}");
        Console.WriteLine($"  deploymentId {payload.DeploymentId}");
        Console.WriteLine($"  edition      {payload.Edition}");
        Console.WriteLine($"  modules      {string.Join(",", payload.Modules ?? [])}");
        Console.WriteLine($"  seats        {payload.Seats}");
        Console.WriteLine($"  notBefore    {Format(payload.NotBeforeUtc)}");
        Console.WriteLine($"  hardExpires  {Format(payload.HardExpiresUtc)}");
        Console.WriteLine($"  supportEnds  {Format(payload.SupportEndsUtc)}");
        Console.WriteLine($"  updatesEnds  {Format(payload.UpdatesEndsUtc)}");
        return 0;
    }

    private static async Task<RSA?> ResolveKeyAsync(Options options, string keyId)
    {
        if (options.TryGetValue("public-key", out var path))
        {
            var rsa = RSA.Create();
            try
            {
                await ImportPemAsync(rsa, path).ConfigureAwait(false);
                return rsa;
            }
            catch
            {
                rsa.Dispose();
                throw;
            }
        }

        if (string.Equals(options.GetValue("key-source"), "compiled", StringComparison.Ordinal))
        {
            // The same provider the product wires in LicensingModule, so this is the shipped trust anchor
            // and not a copy of it that could drift.
            return new CompiledLicenseSigningKeyProvider().CreatePublicKey(keyId);
        }

        throw new ArgumentException("Pass --public-key <pem> or --key-source compiled.");
    }

    private static async Task ImportPemAsync(RSA rsa, string path)
    {
        var pem = await File.ReadAllTextAsync(path, CancellationToken.None).ConfigureAwait(false);
        rsa.ImportFromPem(pem.AsSpan());
    }

    private static string Format(DateTime? value) => value?.ToString("O", CultureInfo.InvariantCulture) ?? "-";

    private static DateTime Parse(string value) =>
        DateTime.TryParse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
            : throw new ArgumentException($"'{value}' is not an ISO-8601 date-time.");
}
