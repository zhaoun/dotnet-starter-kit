using FSH.Modules.Files.Contracts.Authorization;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Framework.Shared.Identity.Authorization;
using FSH.Framework.Web.Idempotency;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Files.Features.v1.FinalizeRevisionUpload;

public static class FinalizeRevisionUploadEndpoint
{
    internal static RouteHandlerBuilder MapFinalizeRevisionUploadEndpoint(this IEndpointRouteBuilder endpoints)
        => endpoints.MapPost("/{id:guid}/revisions/{revisionId:guid}/finalize",
                async (Guid id, Guid revisionId, IMediator mediator, CancellationToken ct) =>
                    Results.Ok(await mediator.Send(new FinalizeRevisionUploadCommand(id, revisionId), ct)))
            .WithName("FinalizeFileRevisionUpload")
            .WithSummary("Publish a pending file revision after the browser PUT completes")
            .RequirePermission(FilesPermissions.Upload)
            .WithIdempotency();
}
