using FSH.Modules.Private.Licensing.Contracts.Dtos;

namespace FSH.Modules.Private.Licensing;

/// <summary>
/// The outcome of verifying one license document. A record with an explicit state and a reason, never a
/// boolean: the status payload and the enforcement gate both have to tell the operator <em>what</em> is
/// wrong and what will fix it, and a false tells them nothing.
/// </summary>
/// <param name="State">The verification outcome.</param>
/// <param name="Reason">Short, stable, machine-readable English token (e.g. <c>signature-mismatch</c>).
/// Logged and surfaced verbatim; never a format argument, so it stays culture-insensitive.</param>
/// <param name="Payload">The signed payload when the signature and key checked out, otherwise null. A
/// hard-expired or not-yet-valid document still carries it — entitlement data is not a secret.</param>
/// <param name="KeyId">The key the document named, when the document was structurally readable.</param>
public sealed record LicenseVerificationResult(LicenseState State, string Reason, LicensePayload? Payload, string? KeyId)
{
    /// <summary>
    /// True when the document is authentic for THIS installation but its dates currently refuse writes
    /// (<c>notBeforeUtc</c> not reached or <c>hardExpiresUtc</c> passed) — as opposed to
    /// <see cref="IsUnusable"/>, where the document itself is not accepted at all.
    /// </summary>
    public bool IsAuthenticButGated => State is LicenseState.NotYetValid or LicenseState.HardExpired;

    /// <summary>True when nothing about this document can be trusted: gate with 403, never with 423.</summary>
    public bool IsUnusable => State is not (LicenseState.Valid or LicenseState.NotYetValid or LicenseState.HardExpired);
}
