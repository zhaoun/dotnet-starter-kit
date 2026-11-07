using FSH.Modules.Private.Owner.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Private.Owner.Contracts.v1.GetBackupPlan;

/// <summary>
/// Produces the backup and restore procedure for this installation, with the connection details already
/// filled in. The application never runs the commands — see <see cref="BackupPlanDto"/> for why the
/// operator does.
/// </summary>
public sealed record GetBackupPlanQuery : IQuery<BackupPlanDto>;
