using FSH.Modules.Private.Licensing.Contracts.Dtos;

namespace FSH.Modules.Private.Licensing;

/// <summary>
/// The enforcement/reporting view of the installed license: what the gate must do, plus what the
/// operator must be told. Both the middleware and the status endpoint read this, so the answer a
/// client sees and the decision a request gets can never drift apart.
/// </summary>
/// <param name="State">Verification outcome of the stored document.</param>
/// <param name="Reason">Machine-readable reason behind that outcome.</param>
/// <param name="IsBlocked">True when the gate must refuse with 403 — the document is absent or not
/// accepted for this installation. Nothing about the HTTP method changes this.</param>
/// <param name="IsReadOnly">True when the product is licensed but its hard expiry has passed: reads,
/// exports and the licensing endpoints keep working, writes are refused with 423. This is the whole
/// point of the "expiry never locks data" rule, so it is a first-class flag rather than something a
/// caller infers from a date.</param>
/// <param name="HasSupportExpired">Reported only. A lapsed support term changes nothing about what runs.</param>
/// <param name="HasUpdatesExpired">Reported only. A lapsed update term changes nothing about what runs.</param>
/// <param name="Snapshot">The snapshot these were derived from (deployment id, payload, key id, dates).</param>
public sealed record LicenseStateInfo(
    LicenseState State,
    string Reason,
    bool IsBlocked,
    bool IsReadOnly,
    bool HasSupportExpired,
    bool HasUpdatesExpired,
    LicenseSnapshot Snapshot)
{
    /// <summary>
    /// Whether a method survives the read-only state. The 403 cases are decided by
    /// <see cref="IsBlocked"/> alone, so a license that is not blocked at all allows everything: only
    /// <see cref="IsReadOnly"/> narrows the verbs, and it narrows them to GET/HEAD/OPTIONS — idempotent
    /// reads, which is exactly what "expiry never locks data" promises. TRACE is excluded: it is not a
    /// read of the customer's own data and most infrastructure refuses it anyway.
    /// </summary>
    public bool MethodAllowedWhileReadOnly(string method) =>
        !IsReadOnly || method is "GET" or "HEAD" or "OPTIONS";
}

/// <summary>
/// Turns a stored license into the enforcement decision. Deliberately a thin, deterministic service:
/// it holds no state of its own so it can be a singleton and be tested by pinning a
/// <see cref="TimeProvider"/>.
/// </summary>
public interface ILicenseStateService
{
    /// <summary>Current decision, verified against the file on disk (or its cached snapshot).</summary>
    ValueTask<LicenseStateInfo> GetAsync(CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public sealed class LicenseStateService(ILicenseStore store, TimeProvider timeProvider) : ILicenseStateService
{
    /// <inheritdoc />
    public async ValueTask<LicenseStateInfo> GetAsync(CancellationToken cancellationToken = default)
    {
        var snapshot = await store.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        var result = snapshot.Result;
        var payload = result.Payload;
        var nowUtc = timeProvider.GetUtcNow().UtcDateTime;

        // Support and update terms are computed here and nowhere else, so the status payload and any
        // future alerting read the same rule: lapsed entitlements are reported, never enforced. A payload
        // only exists here once the signature verified, so nothing lapsed can be reported for a document
        // we do not trust.
        var hasSupportExpired = payload?.SupportEndsUtc is { } supportEndsUtc && nowUtc > SpecifyUtc(supportEndsUtc);
        var hasUpdatesExpired = payload?.UpdatesEndsUtc is { } updatesEndsUtc && nowUtc > SpecifyUtc(updatesEndsUtc);

        return new LicenseStateInfo(
            State: result.State,
            Reason: result.Reason,
            IsBlocked: result.IsUnusable,
            IsReadOnly: result.State == LicenseState.HardExpired,
            HasSupportExpired: hasSupportExpired,
            HasUpdatesExpired: hasUpdatesExpired,
            Snapshot: snapshot);
    }

    private static DateTime SpecifyUtc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
}
