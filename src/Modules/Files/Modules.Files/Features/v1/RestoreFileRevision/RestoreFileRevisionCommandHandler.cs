using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Files.Contracts;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Localization;
using FSH.Modules.Files.Services;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Files.Features.v1.RestoreFileRevision;

public sealed class RestoreFileRevisionCommandHandler(
    FilesDbContext db,
    FileAccessPolicyRegistry policies,
    FileRevisionPublisher publisher,
    ICurrentUser currentUser)
    : ICommandHandler<RestoreFileRevisionCommand, FileAssetDto>
{
    public async ValueTask<FileAssetDto> Handle(RestoreFileRevisionCommand cmd, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var userId = currentUser.GetUserId().ToString();
        var file = await db.FileAssets
            .FirstOrDefaultAsync(x => x.Id == cmd.FileAssetId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("file not found").Localized<FilesResources>("Files.FileNotFound");
        var policy = policies.Resolve(file.OwnerType)
            ?? throw new NotFoundException("file not found").Localized<FilesResources>("Files.FileNotFound");
        var context = new FileAccessContext(file.Id, file.OwnerType, file.OwnerId, file.CreatedByUserId, (int)file.Visibility);
        if (!await policy.CanModifyAsync(context, userId, cancellationToken).ConfigureAwait(false))
        {
            throw new ForbiddenException("not allowed to modify this file").Localized<FilesResources>("Files.NotAllowedToModify");
        }

        return await publisher.RestoreAsync(file.Id, cmd.RevisionId, userId, cmd.Note, cancellationToken)
            .ConfigureAwait(false);
    }
}
