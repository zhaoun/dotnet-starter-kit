using FSH.Framework.Shared.Identity.Authorization;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxMonitoring;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Platform.Features.v1.Ai.SandboxMonitoring;

public static class ListAiSandboxInstancesEndpoint
{
    internal static RouteHandlerBuilder MapListAiSandboxInstancesEndpoint(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/sandbox/instances", async (
                [AsParameters] ListAiSandboxInstancesQuery query,
                IMediator mediator,
                CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(query, ct)))
            .WithName("ListOperatorAiSandboxInstances")
            .WithSummary("List sandbox instances across tenants")
            .RequirePermission(AiPermissions.Ai.MonitorSandboxes)
            .Produces<PagedResponse<AiSandboxInstanceDto>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
}
