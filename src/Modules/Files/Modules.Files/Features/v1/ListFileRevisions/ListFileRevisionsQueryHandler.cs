using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Persistence;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Files.Contracts;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Contracts.v1.Queries;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using FSH.Modules.Files.Localization;
using FSH.Modules.Files.Services;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Files.Features.v1.ListFileRevisions;

public sealed class ListFileRevisionsQueryHandler(
    FilesDbContext db,
    FileAccessPolicyRegistry policies,
    ICurrentUser currentUser)
    : IQueryHandler<ListFileRevisionsQuery, PagedResponse<FileRevisionDto>>
{
    public async ValueTask<PagedResponse<FileRevisionDto>> Handle(ListFileRevisionsQuery query, CancellationToken cancellationToken)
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

        var page = Math.Max(1, query.PageNumber);
        var size = Math.Clamp(query.PageSize, 1, 100);
        var baseQuery = db.FileRevisions.AsNoTracking()
            .Where(r => r.FileAssetId == file.Id && r.VersionNumber != null)
            .OrderByDescending(r => r.VersionNumber);
        var total = await baseQuery.LongCountAsync(cancellationToken).ConfigureAwait(false);
        var rows = await baseQuery
            .Skip(PaginationExtensions.GetOffset(page, size))
            .Take(size)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return new PagedResponse<FileRevisionDto>
        {
            Items = rows.Select(r => new FileRevisionDto(
                r.Id, r.FileAssetId, r.VersionNumber!.Value, r.OriginalFileName, r.ContentType, r.SizeBytes,
                r.Status, (int)r.ScanStatus, r.Source, r.RestoredFromRevisionId, r.Note,
                r.CreatedByUserId, r.CreatedAtUtc, r.Id == file.CurrentRevisionId)).ToList(),
            PageNumber = page,
            PageSize = size,
            TotalCount = total,
            TotalPages = (int)Math.Ceiling(total / (double)size),
        };
    }
}
