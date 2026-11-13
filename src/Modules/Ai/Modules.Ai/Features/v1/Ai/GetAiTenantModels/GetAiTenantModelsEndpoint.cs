using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiTenantModels;

public static class GetAiTenantModelsEndpoint
{
    internal static RouteHandlerBuilder MapGetAiTenantModelsEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/tenant-models", async (IMediator mediator, CancellationToken ct) =>
        {
            AiTenantModelsDto result = await mediator.Send(new GetAiTenantModelsQuery(), ct);
            return TypedResults.Ok(result);
        })
        .WithName("GetAiTenantModels")
        .WithSummary("Read the current tenant's allowed AI models and the platform catalog")
        .RequirePermission(AiPermissions.Ai.ManageTenant)
        .Produces<AiTenantModelsDto>(StatusCodes.Status200OK);
    }
}