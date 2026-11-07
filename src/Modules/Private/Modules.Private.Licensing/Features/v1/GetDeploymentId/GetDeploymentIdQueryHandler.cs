using FSH.Modules.Private.Licensing.Contracts.Dtos;
using FSH.Modules.Private.Licensing.Contracts.v1.GetDeploymentId;
using Mediator;

namespace FSH.Modules.Private.Licensing.Features.v1.GetDeploymentId;

/// <summary>
/// Returns this installation's deployment id, creating and persisting it on first call. The value the
/// operator copies into the vendor's order so the signed document can be bound to it.
/// </summary>
public sealed class GetDeploymentIdQueryHandler(ILicenseStore store)
    : IQueryHandler<GetDeploymentIdQuery, DeploymentIdDto>
{
    public async ValueTask<DeploymentIdDto> Handle(
        GetDeploymentIdQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var deploymentId = await store.GetDeploymentIdAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = await store.GetSnapshotAsync(cancellationToken).ConfigureAwait(false);

        return new DeploymentIdDto(deploymentId, snapshot.Result.State);
    }
}
