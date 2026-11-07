namespace FSH.Modules.Private.Licensing.Contracts.Dtos;

/// <summary>
/// The whole license picture of this installation, as the operator reads it. Every field is
/// explainable: the <c>State</c> plus <c>Reason</c> pair says what gate the enforcement
/// middleware applied, and the three independent date dimensions say which of them (if any) has
/// lapsed. Dates are UTC instants rendered by the client, never formatted here.
/// </summary>
/// <param name="State">The verification outcome for the document currently stored on disk.</param>
/// <param name="Reason">Short machine-readable English reason (e.g. <c>signature-mismatch</c>), safe to log.</param>
/// <param name="IsReadOnly">True only when a hard expiry has passed: writes are blocked, reads and exports are not.</param>
/// <param name="IsBlocked">True when the gate refuses the request outright (403).</param>
/// <param name="DeploymentId">This installation's id — the value the operator sends to the vendor.</param>
/// <param name="Edition">Licensed edition string from the document; null when nothing valid is stored.</param>
/// <param name="Modules">Module keys the license entitles; empty when nothing valid is stored.</param>
/// <param name="Seats">Licensed seat count; 0 when nothing valid is stored.</param>
/// <param name="KeyId">Vendor key that signed the document (for rotation reporting); null when unsigned/unreadable.</param>
/// <param name="IssuedUtc">When the vendor issued the document.</param>
/// <param name="NotBeforeUtc">Optional activation date; the document is rejected until then.</param>
/// <param name="HardExpiresUtc">Optional hard stop — the only date that changes what requests succeed.</param>
/// <param name="SupportEndsUtc">Support entitlement end. Reported only; it never blocks a request.</param>
/// <param name="UpdatesEndsUtc">Update entitlement end. Reported only; it never blocks a request.</param>
/// <param name="HasSupportExpired">Convenience flag for the UI, computed against the verification instant.</param>
/// <param name="HasUpdatesExpired">Convenience flag for the UI, computed against the verification instant.</param>
/// <param name="CheckedAtUtc">When this snapshot was last verified (file read / import).</param>
public sealed record LicenseStatusDto(
    LicenseState State,
    string Reason,
    bool IsReadOnly,
    bool IsBlocked,
    string DeploymentId,
    string? Edition,
    IReadOnlyList<string> Modules,
    int Seats,
    string? KeyId,
    DateTime? IssuedUtc,
    DateTime? NotBeforeUtc,
    DateTime? HardExpiresUtc,
    DateTime? SupportEndsUtc,
    DateTime? UpdatesEndsUtc,
    bool HasSupportExpired,
    bool HasUpdatesExpired,
    DateTime CheckedAtUtc);
