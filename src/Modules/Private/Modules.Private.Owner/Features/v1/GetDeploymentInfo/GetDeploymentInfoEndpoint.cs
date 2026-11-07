using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Private.Owner.Contracts.Authorization;
using FSH.Modules.Private.Owner.Contracts.Dtos;
using FSH.Modules.Private.Owner.Contracts.v1.GetDeploymentInfo;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Private.Owner.Features.v1.GetDeploymentInfo;

/// <summary><c>GET api/v1/system/deployment</c> — what this installation is and how it is wired.</summary>
public static class GetDeploymentInfoEndpoint
{
    internal static RouteHandlerBuilder Map(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/deployment", Handler)
            .WithName("GetDeploymentInfo")
            .WithSummary("Read deployment version and effective integration settings")
            .RequirePermission(OwnerPermissions.System.View)
            .WithDescription("Reports the running version, the database target, and whether SMTP, object storage and Redis are configured. Credential values are never returned — only whether they are present — so this payload is safe to screenshot into a support ticket.")
            .Produces<DeploymentInfoDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
    }

    private static async Task<Ok<DeploymentInfoDto>> Handler(IMediator dispatcher, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);

        var info = await dispatcher.Send(new GetDeploymentInfoQuery(), cancellationToken).ConfigureAwait(false);
        return TypedResults.Ok(info);
    }
}
