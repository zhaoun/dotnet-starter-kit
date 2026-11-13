using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiUserModels;

public static class GetAiUserModelsEndpoint
{
    internal static RouteHandlerBuilder MapGetAiUserModelsEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/users/{userId:guid}/models", async (
            Guid userId,
            IMediator mediator,
            CancellationToken ct) =>
        {
            AiUserModelsDto result = await mediator.Send(new GetAiUserModelsQuery(userId), ct);
            return TypedResults.Ok(result);
        })
        .WithName("GetAiUserModels")
        .WithSummary("Read a user's allowed AI models and the tenant's effective catalog")
        .RequirePermission(AiPermissions.Ai.ManageUsers)
        .Produces<AiUserModelsDto>(StatusCodes.Status200OK);
    }
}