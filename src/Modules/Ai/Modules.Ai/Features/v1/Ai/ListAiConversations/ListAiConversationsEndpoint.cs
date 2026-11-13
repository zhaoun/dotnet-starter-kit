using FSH.Framework.Shared.Identity.Authorization;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Authorization;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Ai.Features.v1.Ai.ListAiConversations;

public static class ListAiConversationsEndpoint
{
    internal static RouteHandlerBuilder MapListAiConversationsEndpoint(this IEndpointRouteBuilder endpoints)
    {
        return endpoints.MapGet("/conversations", async (
            string? search,
            AiConversationStatus? status,
            int? pageNumber,
            int? pageSize,
            string? sortBy,
            string? sortDir,
            IMediator mediator,
            CancellationToken ct) =>
        {
            var query = new ListAiConversationsQuery
            {
                Search = search,
                Status = status,
                PageNumber = pageNumber ?? 1,
                PageSize = pageSize ?? 20,
                SortBy = sortBy,
                SortDir = sortDir,
            };
            PagedResponse<AiConversationDto> page = await mediator.Send(query, ct);
            return TypedResults.Ok(page);
        })
        .WithName("ListAiConversations")
        .WithSummary("List AI conversations for the current tenant")
        .RequirePermission(AiPermissions.Ai.View)
        .Produces<PagedResponse<AiConversationDto>>(StatusCodes.Status200OK);
    }
}
