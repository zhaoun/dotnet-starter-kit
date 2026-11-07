using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Private.Licensing.Contracts.Authorization;
using FSH.Modules.Private.Licensing.Contracts.Dtos;
using FSH.Modules.Private.Licensing.Contracts.v1.GetDeploymentId;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Private.Licensing.Features.v1.GetDeploymentId;

/// <summary><c>GET api/v1/licensing/deployment-id</c> — the id the vendor binds a license to.</summary>
public static class GetDeploymentIdEndpoint
{
    internal static RouteHandlerBuilder Map(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/deployment-id", Handler)
            .WithName("GetDeploymentId")
            .WithSummary("Read this installation's deployment id")
            .RequirePermission(LicensingPermissions.License.View)
            .WithDescription("Returns the GUID generated once on this installation and never rewritten. Send it to the vendor; the license document they return is signed for exactly this value, which is what makes a license non-transferable between installations.")
            .Produces<DeploymentIdDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Ok<DeploymentIdDto>> Handler(
        IMediator dispatcher,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);

        var deploymentId = await dispatcher.Send(new GetDeploymentIdQuery(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(deploymentId);
    }
}
