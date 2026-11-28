using FSH.Modules.Files.Contracts.Authorization;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Framework.Shared.Identity.Authorization;
using FSH.Framework.Web.Idempotency;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FSH.Modules.Files.Features.v1.RestoreFileRevision;

public static class RestoreFileRevisionEndpoint
{
    internal static RouteHandlerBuilder MapRestoreFileRevisionEndpoint(this IEndpointRouteBuilder endpoints)
        => endpoints.MapPost("/{id:guid}/revisions/{revisionId:guid}/restore",
                async (Guid id, Guid revisionId, RestoreFileRevisionCommand command, IMediator mediator, CancellationToken ct) =>
                    Results.Ok(await mediator.Send(command with { FileAssetId = id, RevisionId = revisionId }, ct)))
            .WithName("RestoreFileRevision")
            .WithSummary("Restore a historical revision as a new current version")
            .RequirePermission(FilesPermissions.Upload)
            .WithIdempotency();
}
