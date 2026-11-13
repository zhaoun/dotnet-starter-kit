using FSH.Framework.Shared.Identity.Authorization;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.ListAiMessages;

public static class ListAiMessagesEndpoint
{
    internal static RouteHandlerBuilder MapListAiMessagesEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/conversations/{conversationId:guid}/messages", async (
            Guid conversationId,
            int? pageNumber,
            int? pageSize,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var query = new ListAiMessagesQuery
            {
                ConversationId = conversationId,
                PageNumber = pageNumber ?? 1,
                PageSize = pageSize ?? 50,
            };
            PagedResponse<AiMessageDto> page = await mediator.Send(query, ct);
            return TypedResults.Ok(page);
        })
        .WithName("ListAiMessages")
        .WithSummary("List a conversation's transcript, oldest first")
        .RequirePermission(AiPermissions.Ai.View)
        .Produces<PagedResponse<AiMessageDto>>(StatusCodes.Status200OK);
    }
}
