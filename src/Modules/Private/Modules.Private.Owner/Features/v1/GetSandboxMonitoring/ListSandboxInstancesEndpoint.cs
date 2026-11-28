using FSH.Framework.Shared.Identity.Authorization;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxMonitoring;
using FSH.Modules.Private.Owner.Contracts.Authorization;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Private.Owner.Features.v1.GetSandboxMonitoring;

public static class ListSandboxInstancesEndpoint
{
    internal static RouteHandlerBuilder Map(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapGet("/sandbox/instances", async (
                [AsParameters] ListAiSandboxInstancesQuery query,
                IMediator mediator,
                CancellationToken ct) =>
                TypedResults.Ok(await mediator.Send(query, ct)))
            .WithName("ListLocalSandboxInstances")
            .WithSummary("List this installation's sandbox instances")
            .RequirePermission(OwnerPermissions.System.SandboxView)
            .Produces<PagedResponse<AiSandboxInstanceDto>>(StatusCodes.Status200OK)
            .Produces(StatusCodes.Status401Unauthorized)
            .Produces(StatusCodes.Status403Forbidden);
}
