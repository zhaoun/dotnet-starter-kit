using FSH.Modules.Private.Owner.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Private.Owner.Contracts.v1.GetDeploymentInfo;

/// <summary>
/// Reads what this installation is and how it is configured. Read-only, non-secret by construction:
/// credential presence is reported as a boolean because the payload is rendered in a browser and copied
/// into the audit trail.
/// </summary>
public sealed record GetDeploymentInfoQuery : IQuery<DeploymentInfoDto>;
