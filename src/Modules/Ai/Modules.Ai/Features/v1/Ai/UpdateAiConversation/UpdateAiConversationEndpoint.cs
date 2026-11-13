using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.UpdateAiConversation;

public static class UpdateAiConversationEndpoint
{
    /// <summary>Both fields optional: one endpoint covers rename, archive and unarchive.</summary>
    public sealed record UpdateAiConversationRequest(string? Title, AiConversationStatus? Status);

    internal static RouteHandlerBuilder MapUpdateAiConversationEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapPatch("/conversations/{conversationId:guid}", async (
            Guid conversationId,
            UpdateAiConversationRequest body,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var conversation = await mediator.Send(
                new UpdateAiConversationCommand(conversationId, body.Title, body.Status), ct);
            return TypedResults.Ok(conversation);
        })
        .WithName("UpdateAiConversation")
        .WithSummary("Rename, archive or restore an AI conversation")
        .RequirePermission(AiPermissions.Ai.Update)
        .Produces<AiConversationDto>(StatusCodes.Status200OK);
    }
}
