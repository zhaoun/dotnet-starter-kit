using FSH.Modules.Auditing.Contracts;
using FSH.Modules.Files.Contracts.Authorization;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Framework.Shared.Identity.Authorization;
using FSH.Framework.Web.Idempotency;
using Mediator;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Files.Features.v1.RequestRevisionUploadUrl;

public static class RequestRevisionUploadUrlEndpoint
{
    internal static RouteHandlerBuilder MapRequestRevisionUploadUrlEndpoint(this IEndpointRouteBuilder endpoints)
    {
        var ttl = TimeSpan.FromMinutes(
            endpoints.ServiceProvider.GetRequiredService<IOptions<FilesOptions>>().Value.UploadUrlTtlMinutes);
        return endpoints.MapPost("/{id:guid}/revisions/upload-url",
                async (Guid id, RequestRevisionUploadUrlCommand command, IMediator mediator, CancellationToken ct) =>
                    Results.Ok(await mediator.Send(command with { FileAssetId = id }, ct)))
            .WithName("RequestFileRevisionUploadUrl")
            .WithSummary("Mint a presigned PUT URL for a new revision of an existing file")
            .RequirePermission(FilesPermissions.Upload)
            .WithIdempotency(ttl)
            .NoAuditBody();
    }
}
