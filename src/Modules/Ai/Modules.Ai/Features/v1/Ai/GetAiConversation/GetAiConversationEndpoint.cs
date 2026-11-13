using FSH.Framework.Shared.Identity.Authorization;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiConversation;

public static class GetAiConversationEndpoint
{
    internal static RouteHandlerBuilder MapGetAiConversationEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/conversations/{conversationId:guid}", async (
            Guid conversationId,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var conversation = await mediator.Send(new GetAiConversationQuery(conversationId), ct);
            return TypedResults.Ok(conversation);
        })
        .WithName("GetAiConversation")
        .WithSummary("Get one AI conversation")
        .RequirePermission(AiPermissions.Ai.View)
        .Produces<AiConversationDto>(StatusCodes.Status200OK);
    }
}
