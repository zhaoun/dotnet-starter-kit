namespace FSH.Modules.Private.Licensing.Contracts.Dtos;

/// <summary>
/// Every state the license check on this installation can be in. Deliberately one flat enum shared by
/// the verification result, the status payload and the enforcement gate: the operator must be able to
/// tell <em>why</em> the product refuses a request (an unsigned document and a document signed for a
/// different deployment need completely different remediation), so a boolean would not do.
/// </summary>
public enum LicenseState
{
    /// <summary>No <c>license.json</c> in the data directory (or it could not be read at all).</summary>
    Missing = 0,

    /// <summary>Signature, deployment binding and dates all check out. Full access.</summary>
    Valid = 1,

    /// <summary><c>notBeforeUtc</c> is in the future — the document is genuine but not active yet.</summary>
    NotYetValid = 2,

    /// <summary>
    /// <c>hardExpiresUtc</c> has passed: the product keeps serving reads and exports and blocks
    /// writes. An expiry NEVER locks data away from its owner.
    /// </summary>
    HardExpired = 3,

    /// <summary>Signature valid, but bound to another <c>deploymentId</c>. Treated as not installed.</summary>
    WrongDeployment = 4,

    /// <summary><c>keyId</c> is not one of the public keys compiled into this build.</summary>
    UnknownKey = 5,

    /// <summary>Bytes do not match the signature under the named key (tampered or truncated).</summary>
    InvalidSignature = 6,

    /// <summary>Not JSON, not an object, missing members, bad <c>alg</c>, or values of the wrong shape.</summary>
    Malformed = 7
}
