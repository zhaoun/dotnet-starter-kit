using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Services;
using Mediator;

namespace FSH.Modules.Files.Features.v1.FinalizeRevisionUpload;

public sealed class FinalizeRevisionUploadCommandHandler(
    FileRevisionPublisher publisher,
    ICurrentUser currentUser)
    : ICommandHandler<FinalizeRevisionUploadCommand, FileAssetDto>
{
    public async ValueTask<FileAssetDto> Handle(FinalizeRevisionUploadCommand cmd, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var tenantId = currentUser.GetTenant() ?? throw new UnauthorizedException("invalid tenant")
            .Localized("Error.InvalidTenant");
        var userId = currentUser.GetUserId().ToString();
        return await publisher.PublishAsync(cmd.FileAssetId, cmd.RevisionId, tenantId, userId, cancellationToken)
            .ConfigureAwait(false);
    }
}
