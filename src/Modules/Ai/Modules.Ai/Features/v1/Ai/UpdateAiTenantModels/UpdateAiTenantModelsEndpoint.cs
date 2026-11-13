using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.UpdateAiTenantModels;

public static class UpdateAiTenantModelsEndpoint
{
    public sealed record UpdateAiTenantModelsRequest(string[] AllowedModels, string? DefaultModel);

    internal static RouteHandlerBuilder MapUpdateAiTenantModelsEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapPut("/tenant-models", async (
            UpdateAiTenantModelsRequest body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            AiTenantModelsDto result = await mediator.Send(
                new UpdateAiTenantModelsCommand(body.AllowedModels, body.DefaultModel), ct);
            return TypedResults.Ok(result);
        })
        .WithName("UpdateAiTenantModels")
        .WithSummary("Set the current tenant's allowed AI models and default model")
        .RequirePermission(AiPermissions.Ai.ManageTenant)
        .Produces<AiTenantModelsDto>(StatusCodes.Status200OK);
    }
}