using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.UpdateAiUserModels;

public static class UpdateAiUserModelsEndpoint
{
    public sealed record UpdateAiUserModelsRequest(string[] AllowedModels);

    internal static RouteHandlerBuilder MapUpdateAiUserModelsEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapPut("/users/{userId:guid}/models", async (
            Guid userId,
            UpdateAiUserModelsRequest body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            AiUserModelsDto result = await mediator.Send(
                new UpdateAiUserModelsCommand(userId, body.AllowedModels), ct);
            return TypedResults.Ok(result);
        })
        .WithName("UpdateAiUserModels")
        .WithSummary("Set a user's allowed AI models within the current tenant")
        .RequirePermission(AiPermissions.Ai.ManageUsers)
        .Produces<AiUserModelsDto>(StatusCodes.Status200OK);
    }
}