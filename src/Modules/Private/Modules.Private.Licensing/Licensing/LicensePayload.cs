namespace FSH.Modules.Private.Licensing;

/// <summary>
/// The signed part of a license document — everything the vendor committed to. Fields are nullable /
/// optional-shaped on purpose: a document that fails to deserialize into a usable payload is a
/// <c>malformed</c> outcome the API must be able to explain, not an exception at the call site. The
/// verifier calls <see cref="Validate"/> and only hands on a payload that passed.
/// </summary>
/// <param name="LicenseId">Vendor-side identifier of this license grant.</param>
/// <param name="DeploymentId">The installation this document is bound to.</param>
/// <param name="Edition">Licensed edition string (free text agreed with the vendor).</param>
/// <param name="Modules">Module keys the license entitles. Carried into the status payload; enforcement of
/// per-module entitlement is the composition root's decision, not this module's.</param>
/// <param name="Seats">Licensed seat count. Reported, not enforced here.</param>
/// <param name="IssuedUtc">When the vendor produced the document.</param>
/// <param name="NotBeforeUtc">Optional activation date — before it the document is refused.</param>
/// <param name="HardExpiresUtc">Optional hard stop. When it has passed the product goes read-only;
/// it never makes data unreadable.</param>
/// <param name="SupportEndsUtc">Support entitlement end. Reported only, never enforced.</param>
/// <param name="UpdatesEndsUtc">Update entitlement end. Reported only, never enforced.</param>
public sealed record LicensePayload(
    string? LicenseId,
    string? DeploymentId,
    string? Edition,
    IReadOnlyList<string>? Modules,
    int? Seats,
    DateTime? IssuedUtc,
    DateTime? NotBeforeUtc,
    DateTime? HardExpiresUtc,
    DateTime? SupportEndsUtc,
    DateTime? UpdatesEndsUtc)
{
    /// <summary>
    /// Checks the members a document must carry and returns the first failure as a short machine-readable
    /// reason (null when the payload is usable). Kept separate from deserialization so <c>missing
    /// deploymentId</c> and <c>not-json</c> are distinguishable in the status payload.
    /// </summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(LicenseId))
        {
            return "payload-missing-license-id";
        }

        if (string.IsNullOrWhiteSpace(DeploymentId))
        {
            return "payload-missing-deployment-id";
        }

        if (string.IsNullOrWhiteSpace(Edition))
        {
            return "payload-missing-edition";
        }

        if (Modules is null)
        {
            return "payload-missing-modules";
        }

        if (Seats is null || Seats.Value < 0)
        {
            return "payload-missing-seats";
        }

        if (IssuedUtc is null)
        {
            return "payload-missing-issued-utc";
        }

        // The two entitlement dates are mandatory: the whole product decision ("support lapsed is a
        // report, not a gate") is only auditable if the document always states them.
        if (SupportEndsUtc is null)
        {
            return "payload-missing-support-ends-utc";
        }

        if (UpdatesEndsUtc is null)
        {
            return "payload-missing-updates-ends-utc";
        }

        if (NotBeforeUtc is not null && HardExpiresUtc is not null && NotBeforeUtc > HardExpiresUtc)
        {
            return "payload-validity-window-inverted";
        }

        return null;
    }
}
