using FSH.Framework.Shared.Identity.Authorization;
using FSH.Framework.Web.Idempotency;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.CreateAiConversation;

public static class CreateAiConversationEndpoint
{
    internal static RouteHandlerBuilder MapCreateAiConversationEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapPost("/conversations", async (
            CreateAiConversationCommand command,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var id = await mediator.Send(command, ct);
            return TypedResults.Created($"/api/v1/ai/conversations/{id}", id);
        })
        .WithName("CreateAiConversation")
        .WithSummary("Start a new AI conversation")
        .RequirePermission(AiPermissions.Ai.Create)
        .WithIdempotency()
        .Produces<Guid>(StatusCodes.Status201Created);
    }
}
