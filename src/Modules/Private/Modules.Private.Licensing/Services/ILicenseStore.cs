namespace FSH.Modules.Private.Licensing;

/// <summary>
/// Reads and writes this installation's license the way the private edition needs it: on the
/// filesystem, next to a stable deployment id, with no database table and no network.
/// Implementations are singletons and must be safe for concurrent requests.
/// </summary>
public interface ILicenseStore
{
    /// <summary>
    /// This installation's deployment id: read from <c>deployment-id.txt</c>, generated and written once
    /// if the file does not exist yet. Never rewritten afterwards — a re-generated id would invalidate a
    /// license the customer already paid for.
    /// </summary>
    ValueTask<string> GetDeploymentIdAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// The current license view, verified at (or before) this call. Cheap to call per request: the hot
    /// path serves a cached immutable snapshot and only re-reads when the file's write stamp moved.
    /// </summary>
    ValueTask<LicenseSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Verifies a candidate document and, only when it is authentic for this deployment, replaces the
    /// stored license atomically. A rejected document leaves the existing license untouched.
    /// </summary>
    ValueTask<LicenseImportOutcome> ImportAsync(string document, CancellationToken cancellationToken = default);
}

/// <summary>
/// Result of an import attempt. Kept explicit (not a boolean + exception) because the endpoint has to
/// answer both "here is your new status" and "your file was refused, the old one still stands".
/// </summary>
/// <param name="Accepted">False when nothing was written.</param>
/// <param name="Snapshot">The resulting view — the newly installed license when accepted, the still-active
/// one when refused.</param>
/// <param name="RejectionReason">The verification reason when refused; null when accepted.</param>
public sealed record LicenseImportOutcome(bool Accepted, LicenseSnapshot Snapshot, string? RejectionReason);
