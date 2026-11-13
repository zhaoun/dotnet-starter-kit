using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiUsage;

public static class GetAiUsageEndpoint
{
    internal static RouteHandlerBuilder MapGetAiUsageEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/usage", async (
            DateTime? fromUtc,
            DateTime? toUtc,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var usage = await mediator.Send(new GetAiUsageQuery(fromUtc, toUtc), ct);
            return TypedResults.Ok(usage);
        })
        .WithName("GetAiUsage")
        .WithSummary("Get AI token usage for the current tenant")
        .RequirePermission(AiPermissions.Ai.Usage)
        .Produces<AiUsageDto>(StatusCodes.Status200OK);
    }
}
