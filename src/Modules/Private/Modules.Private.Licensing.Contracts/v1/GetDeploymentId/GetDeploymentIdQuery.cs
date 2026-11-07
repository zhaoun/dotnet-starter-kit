using FSH.Modules.Private.Licensing.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Private.Licensing.Contracts.v1.GetDeploymentId;

/// <summary>
/// Returns this installation's <c>deploymentId</c>, creating and persisting it on first call. The
/// value is generated locally (it is not derived from any secret) and is the identifier the vendor
/// binds a license document to.
/// </summary>
public sealed record GetDeploymentIdQuery : IQuery<DeploymentIdDto>;
