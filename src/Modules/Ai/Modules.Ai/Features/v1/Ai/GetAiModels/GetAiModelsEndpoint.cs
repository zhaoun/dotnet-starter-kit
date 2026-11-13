using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiModels;

public static class GetAiModelsEndpoint
{
    internal static RouteHandlerBuilder MapGetAiModelsEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/models", async (IMediator mediator, CancellationToken ct) =>
        {
            IReadOnlyList<AiModelDto> models = await mediator.Send(new GetAiModelsQuery(), ct);
            return TypedResults.Ok(models);
        })
        .WithName("GetAiModels")
        .WithSummary("List the AI models available to the current tenant")
        .RequirePermission(AiPermissions.Ai.View)
        .Produces<IReadOnlyList<AiModelDto>>(StatusCodes.Status200OK);
    }
}