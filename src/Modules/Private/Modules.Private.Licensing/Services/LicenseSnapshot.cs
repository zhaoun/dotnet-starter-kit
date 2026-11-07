namespace FSH.Modules.Private.Licensing;

/// <summary>
/// The in-memory view of what is on disk: an immutable snapshot, swapped atomically when the license
/// file changes. Holding a single record (rather than mutable fields) is what makes the gate safe to
/// read from every request thread without a lock.
/// </summary>
/// <param name="DeploymentId">This installation's id.</param>
/// <param name="Result">Verification outcome for <paramref name="DocumentText"/>.</param>
/// <param name="VerifiedUtc">When the verification below ran (the instant its dates were judged against).</param>
/// <param name="DocumentText">The stored document text, null when no license file is present.</param>
/// <param name="SourceTimestampUtc">Last-write stamp of the license file this snapshot was built from,
/// used to notice a file the operator replaced out-of-process. <see cref="DateTime.MinValue"/> when the
/// file did not exist.</param>
public sealed record LicenseSnapshot(
    string DeploymentId,
    LicenseVerificationResult Result,
    DateTime VerifiedUtc,
    string? DocumentText,
    DateTime SourceTimestampUtc)
{
    /// <summary>Seats the license entitles; 0 when nothing authentic is installed.</summary>
    public int Seats => Result.Payload?.Seats ?? 0;
}
