using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxMonitoring;
using FSH.Modules.Private.Owner.Contracts.Authorization;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Private.Owner.Features.v1.GetSandboxMonitoring;

public static class GetSandboxMonitoringEndpoint
{
    internal static RouteHandlerBuilder Map(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/sandbox", async (IMediator mediator, CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(new GetAiSandboxMonitoringQuery(), ct)))
            .WithName("GetLocalSandboxMonitoring")
            .WithSummary("Get this installation's sandbox monitoring snapshot")
            .RequirePermission(OwnerPermissions.System.SandboxView)
            .Produces<AiSandboxMonitoringDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
}
