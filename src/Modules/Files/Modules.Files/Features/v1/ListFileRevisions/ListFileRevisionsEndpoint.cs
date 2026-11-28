using FSH.Modules.Files.Contracts.v1.Queries;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Files.Features.v1.ListFileRevisions;

public static class ListFileRevisionsEndpoint
{
    internal static RouteHandlerBuilder MapListFileRevisionsEndpoint(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet("/{id:guid}/revisions",
                async (Guid id, int? pageNumber, int? pageSize, IMediator mediator, CancellationToken ct) =>
                    Results.Ok(await mediator.Send(new ListFileRevisionsQuery(id, pageNumber ?? 1, pageSize ?? 20), ct)))
            .WithName("ListFileRevisions")
            .WithSummary("List published revisions of a file")
            .RequireAuthorization();
}
