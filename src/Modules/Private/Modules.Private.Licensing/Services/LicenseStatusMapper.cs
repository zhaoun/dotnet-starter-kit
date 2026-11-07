using FSH.Modules.Private.Licensing.Contracts.Dtos;

namespace FSH.Modules.Private.Licensing;

/// <summary>
/// The single place a verified snapshot becomes the status payload clients read. Both the status query
/// and the import command answer with it, so the shape a client sees after an import is identical to the
/// one it sees on a plain read.
/// </summary>
internal static class LicenseStatusMapper
{
    internal static LicenseStatusDto ToDto(LicenseStateInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);

        var snapshot = info.Snapshot;
        var payload = snapshot.Result.Payload;

        return new LicenseStatusDto(
            State: snapshot.Result.State,
            Reason: snapshot.Result.Reason,
            IsReadOnly: info.IsReadOnly,
            IsBlocked: info.IsBlocked,
            DeploymentId: snapshot.DeploymentId,
            Edition: payload?.Edition,
            Modules: payload?.Modules ?? [],
            Seats: payload?.Seats ?? 0,
            KeyId: snapshot.Result.KeyId,
            IssuedUtc: payload?.IssuedUtc,
            NotBeforeUtc: payload?.NotBeforeUtc,
            HardExpiresUtc: payload?.HardExpiresUtc,
            SupportEndsUtc: payload?.SupportEndsUtc,
            UpdatesEndsUtc: payload?.UpdatesEndsUtc,
            HasSupportExpired: info.HasSupportExpired,
            HasUpdatesExpired: info.HasUpdatesExpired,
            CheckedAtUtc: snapshot.VerifiedUtc);
    }
}
