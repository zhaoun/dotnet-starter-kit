using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Storage.Services;
using FSH.Modules.Files.Contracts;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Contracts.v1.Queries;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using FSH.Modules.Files.Localization;
using FSH.Modules.Files.Services;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Files.Features.v1.GetFileRevisionDownloadUrl;

public sealed class GetFileRevisionDownloadUrlQueryHandler(
    FilesDbContext db,
    IStorageService storage,
    FileAccessPolicyRegistry policies,
    ICurrentUser currentUser,
    IOptions<FilesOptions> options)
    : IQueryHandler<GetFileRevisionDownloadUrlQuery, PresignedDownloadResponse>
{
    public async ValueTask<PresignedDownloadResponse> Handle(GetFileRevisionDownloadUrlQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var file = await db.FileAssets.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == query.FileAssetId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("file not found").Localized<FilesResources>("Files.FileNotFound");
        var userId = currentUser.GetUserId().ToString();
        var policy = policies.Resolve(file.OwnerType)
            ?? throw new NotFoundException("file not found").Localized<FilesResources>("Files.FileNotFound");
        var context = new FileAccessContext(file.Id, file.OwnerType, file.OwnerId, file.CreatedByUserId, (int)file.Visibility);
        if (!await policy.CanReadAsync(context, userId, cancellationToken).ConfigureAwait(false))
        {
            throw new NotFoundException("file not found").Localized<FilesResources>("Files.FileNotFound");
        }

        var revision = await db.FileRevisions.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == query.RevisionId && r.FileAssetId == file.Id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("file revision not found").Localized<FilesResources>("Files.RevisionNotFound");
        if (file.Status != FileAssetStatus.Available || revision.Status != FileRevisionStatus.Available)
        {
            throw new CustomException("file is not available", (IEnumerable<string>?)null, System.Net.HttpStatusCode.Conflict)
                .Localized<FilesResources>("Files.NotAvailable");
        }

        var ttl = TimeSpan.FromMinutes(options.Value.DownloadUrlTtlMinutes);
        var mode = query.Inline ? "inline" : "attachment";
        var disposition = $"{mode}; filename=\"{revision.OriginalFileName}\"";
        var url = await storage.GenerateDownloadUrlAsync(revision.StorageKey!, ttl, disposition, cancellationToken)
            .ConfigureAwait(false);
        return new PresignedDownloadResponse(url, DateTimeOffset.UtcNow.Add(ttl));
    }
}
