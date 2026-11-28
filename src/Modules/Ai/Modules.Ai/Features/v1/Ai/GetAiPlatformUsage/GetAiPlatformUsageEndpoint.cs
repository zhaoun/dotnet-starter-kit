using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiPlatformUsage;

public static class GetAiPlatformUsageEndpoint
{
    internal static RouteHandlerBuilder MapGetAiPlatformUsageEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/usage/platform", async (
            DateTime? fromUtc,
            DateTime? toUtc,
            IMediator mediator,
            CancellationToken ct) =>
        {
            AiPlatformUsageDto usage = await mediator.Send(new GetAiPlatformUsageQuery(fromUtc, toUtc), ct);
            return TypedResults.Ok(usage);
        })
        .WithName("GetAiPlatformUsage")
        .WithSummary("Get platform-wide AI token usage across all tenants (operator monitoring)")
        .RequirePermission(AiPermissions.Ai.MonitorPlatform)
        .Produces<AiPlatformUsageDto>(StatusCodes.Status200OK);
    }
}