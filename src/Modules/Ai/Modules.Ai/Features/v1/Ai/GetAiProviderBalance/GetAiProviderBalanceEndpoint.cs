using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiProviderBalance;

public static class GetAiProviderBalanceEndpoint
{
    internal static RouteHandlerBuilder MapGetAiProviderBalanceEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/providers/{providerId}/balance", async (
            string providerId,
            IMediator mediator,
            CancellationToken ct) =>
        {
            AiProviderBalanceDto balance = await mediator.Send(new GetAiProviderBalanceQuery(providerId), ct);
            return TypedResults.Ok(balance);
        })
        .WithName("GetAiProviderBalance")
        .WithSummary("Get a configured AI provider's account balance (operator monitoring)")
        .RequirePermission(AiPermissions.Ai.MonitorPlatform)
        .Produces<AiProviderBalanceDto>(StatusCodes.Status200OK);
    }
}