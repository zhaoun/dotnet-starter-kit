namespace FSH.Modules.Private.Owner.Contracts.Dtos;

/// <summary>
/// The concrete backup / restore procedure for this installation, computed from the live configuration
/// rather than from a generic runbook. The product does NOT execute these commands: shipping
/// <c>pg_dump</c>/<c>pg_restore</c> inside the application image would add a second way to reach the
/// database that bypasses the app's own credentials handling, so the operator runs them where the
/// PostgreSQL client tools already live.
/// </summary>
/// <param name="DumpCommand">Pre-filled <c>pg_dump</c> line; the password is deliberately absent so the
/// command cannot leak it through a shell history entry or a support screenshot.</param>
/// <param name="RestoreCommand">Pre-filled <c>pg_restore</c> line, destructive by design — the notes spell
/// out the stop-the-app step that must precede it.</param>
/// <param name="IntegrityCheckCommand">A checksum line so an archived dump is provably the one taken.</param>
/// <param name="VerificationQueries">Run these after a restore; they answer "did the data come back",
/// which a successful <c>pg_restore</c> exit code does not.</param>
/// <param name="Notes">Ordered operator steps around the two commands.</param>
/// <param name="ClientToolsIncluded">Always false; it is a machine-readable statement of the decision
/// above, so a support tool can tell "not implemented" from "already ran".</param>
public sealed record BackupPlanDto(
    string DumpCommand,
    string RestoreCommand,
    string IntegrityCheckCommand,
    IReadOnlyList<string> VerificationQueries,
    IReadOnlyList<string> Notes,
    bool ClientToolsIncluded);
