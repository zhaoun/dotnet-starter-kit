using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.DeleteAiConversation;

public static class DeleteAiConversationEndpoint
{
    internal static RouteHandlerBuilder MapDeleteAiConversationEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapDelete("/conversations/{conversationId:guid}", async (
            Guid conversationId,
            IMediator mediator,
            CancellationToken ct) =>
        {
            await mediator.Send(new DeleteAiConversationCommand(conversationId), ct);
            return TypedResults.NoContent();
        })
        .WithName("DeleteAiConversation")
        .WithSummary("Delete an AI conversation")
        .RequirePermission(AiPermissions.Ai.Delete)
        .Produces(StatusCodes.Status204NoContent);
    }
}
