using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using FSH.Modules.Files.Localization;
using FSH.Modules.Files.Services;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Files.Features.v1.FinalizeUpload;

public sealed class FinalizeUploadCommandHandler(
    FilesDbContext db,
    FileRevisionPublisher publisher,
    ICurrentUser currentUser)
    : ICommandHandler<FinalizeUploadCommand, FileAssetDto>
{
    public async ValueTask<FileAssetDto> Handle(FinalizeUploadCommand cmd, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var tenantId = currentUser.GetTenant() ?? throw new UnauthorizedException("invalid tenant")
            .Localized("Error.InvalidTenant");
        var userId = currentUser.GetUserId().ToString();
        var asset = await db.FileAssets
            .FirstOrDefaultAsync(f => f.Id == cmd.FileAssetId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("file not found").Localized<FilesResources>("Files.FileNotFound");
        if (!string.Equals(asset.CreatedByUserId, userId, StringComparison.Ordinal))
        {
            throw new ForbiddenException("not your pending file").Localized<FilesResources>("Files.NotYourPendingFile");
        }

        var revisionId = await db.FileRevisions
            .Where(r => r.FileAssetId == asset.Id && r.Status == FileRevisionStatus.PendingUpload)
            .Select(r => r.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (revisionId == Guid.Empty)
        {
            throw new CustomException("file already finalized", (IEnumerable<string>?)null, System.Net.HttpStatusCode.Conflict)
                .Localized<FilesResources>("Files.AlreadyFinalized");
        }

        return await publisher.PublishAsync(asset.Id, revisionId, tenantId, userId, cancellationToken).ConfigureAwait(false);
    }
}
