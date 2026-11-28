using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxMonitoring;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Platform.Features.v1.Ai.SandboxMonitoring;

public static class GetAiSandboxMonitoringEndpoint
{
    internal static RouteHandlerBuilder MapGetAiSandboxMonitoringEndpoint(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/sandbox", async (IMediator mediator, CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(new GetAiSandboxMonitoringQuery(), ct)))
            .WithName("GetOperatorAiSandboxMonitoring")
            .WithSummary("Get the deployment-wide sandbox monitoring snapshot")
            .RequirePermission(AiPermissions.Ai.MonitorSandboxes)
            .Produces<AiSandboxMonitoringDto>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
}
