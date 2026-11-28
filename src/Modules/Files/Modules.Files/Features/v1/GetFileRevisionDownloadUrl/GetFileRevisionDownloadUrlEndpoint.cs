using FSH.Modules.Auditing.Contracts;
using FSH.Modules.Files.Contracts.v1.Queries;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Files.Features.v1.GetFileRevisionDownloadUrl;

public static class GetFileRevisionDownloadUrlEndpoint
{
    internal static RouteHandlerBuilder MapGetFileRevisionDownloadUrlEndpoint(this IEndpointRouteBuilder endpoints)
        => endpoints.MapGet("/{id:guid}/revisions/{revisionId:guid}/url",
                async (Guid id, Guid revisionId, bool? inline, IMediator mediator, CancellationToken ct) =>
                    Results.Ok(await mediator.Send(new GetFileRevisionDownloadUrlQuery(id, revisionId, inline ?? false), ct)))
            .WithName("GetFileRevisionDownloadUrl")
            .WithSummary("Mint a presigned download URL for a specific file revision")
            .RequireAuthorization()
            .NoAuditBody();
}
