using System.Net;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Quota;
using FSH.Framework.Shared.Quota;
using FSH.Framework.Storage.Services;
using FSH.Modules.Files.Contracts;
using FSH.Modules.Files.Contracts.v1.Commands;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using FSH.Modules.Files.Localization;
using FSH.Modules.Files.Services;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Files.Features.v1.RequestRevisionUploadUrl;

public sealed class RequestRevisionUploadUrlCommandHandler(
    FilesDbContext db,
    IStorageService storage,
    FileAccessPolicyRegistry policies,
    IQuotaService quotas,
    ICurrentUser currentUser,
    IOptions<FilesOptions> options)
    : ICommandHandler<RequestRevisionUploadUrlCommand, PresignedUploadResponse>
{
    public async ValueTask<PresignedUploadResponse> Handle(RequestRevisionUploadUrlCommand cmd, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var tenantId = currentUser.GetTenant() ?? throw new UnauthorizedException("invalid tenant")
            .Localized("Error.InvalidTenant");
        var userId = currentUser.GetUserId();
        if (userId == Guid.Empty)
        {
            throw new UnauthorizedException("no current user").Localized("Error.NoCurrentUser");
        }

        var asset = await db.FileAssets
            .FirstOrDefaultAsync(f => f.Id == cmd.FileAssetId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new NotFoundException("file not found").Localized<FilesResources>("Files.FileNotFound");
        var policy = policies.Resolve(asset.OwnerType)
            ?? throw new NotFoundException("file not found").Localized<FilesResources>("Files.FileNotFound");
        var context = new FileAccessContext(asset.Id, asset.OwnerType, asset.OwnerId, asset.CreatedByUserId, (int)asset.Visibility);
        if (!await policy.CanModifyAsync(context, userId.ToString(), cancellationToken).ConfigureAwait(false))
        {
            throw new ForbiddenException("not allowed to modify this file").Localized<FilesResources>("Files.NotAllowedToModify");
        }
        if (asset.Status != FileAssetStatus.Available)
        {
            throw new CustomException("file is not available", (IEnumerable<string>?)null, HttpStatusCode.Conflict)
                .Localized<FilesResources>("Files.NotAvailable");
        }
        if (await db.FileRevisions.AnyAsync(r => r.FileAssetId == asset.Id && r.Status == FileRevisionStatus.PendingUpload, cancellationToken)
            .ConfigureAwait(false))
        {
            throw new CustomException("file already has a pending revision", (IEnumerable<string>?)null, HttpStatusCode.Conflict)
                .Localized<FilesResources>("Files.PendingRevisionExists");
        }

        if (!options.Value.Categories.TryGetValue(cmd.Category, out var category))
        {
            throw new CustomException($"Unknown category '{cmd.Category}'.", (IEnumerable<string>?)null, HttpStatusCode.BadRequest)
                .Localized<FilesResources>("Files.UnknownCategory", cmd.Category);
        }
        var extension = Path.GetExtension(cmd.FileName);
        if (string.IsNullOrWhiteSpace(extension) ||
            !category.AllowedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
        {
            throw new CustomException(
                $"Extension '{extension}' not allowed for category '{cmd.Category}'.",
                (IEnumerable<string>?)null, HttpStatusCode.BadRequest)
                .Localized<FilesResources>("Files.ExtensionNotAllowed", extension, cmd.Category);
        }
        if (cmd.SizeBytes > category.MaxBytes)
        {
            throw new CustomException(
                $"File exceeds max size of {category.MaxBytes} bytes for category '{cmd.Category}'.",
                (IEnumerable<string>?)null, HttpStatusCode.BadRequest)
                .Localized<FilesResources>("Files.FileExceedsMaxSize", category.MaxBytes, cmd.Category);
        }

        var quota = await quotas.CheckAndRecordAsync(
            tenantId, QuotaResource.StorageBytes, cmd.SizeBytes, cancellationToken).ConfigureAwait(false);
        if (!quota.Allowed)
        {
            throw new CustomException(
                $"Storage quota exceeded ({quota.CurrentUsage}/{quota.Limit} bytes).",
                (IEnumerable<string>?)null, (HttpStatusCode)507)
                .Localized<FilesResources>("Files.StorageQuotaExceeded", quota.CurrentUsage, quota.Limit);
        }

        try
        {
            var revisionId = Guid.CreateVersion7();
            var now = DateTimeOffset.UtcNow;
            var stagingKey = StorageKeyBuilder.BuildStaging(
                tenantId, asset.OwnerType, asset.Id, revisionId, cmd.FileName, now, asset.Visibility);
            var ttl = TimeSpan.FromMinutes(options.Value.UploadUrlTtlMinutes);
            var presigned = await storage.GenerateUploadUrlAsync(
                stagingKey, cmd.ContentType, category.MaxBytes, ttl, cancellationToken).ConfigureAwait(false);
            var deadline = now.Add(ttl);
            var revision = FileRevision.CreatePending(
                revisionId, asset.Id, cmd.FileName, cmd.ContentType, cmd.SizeBytes, stagingKey,
                FileRevisionSource.Replacement, userId.ToString(), deadline, cmd.SizeBytes, cmd.Note);
            try
            {
                asset.AddRevision(revision);
            }
            catch (InvalidOperationException)
            {
                throw new CustomException("file already has a pending revision", (IEnumerable<string>?)null, HttpStatusCode.Conflict)
                    .Localized<FilesResources>("Files.PendingRevisionExists");
            }
            db.FileRevisions.Add(revision);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return new PresignedUploadResponse(asset.Id, presigned.Url, presigned.RequiredHeaders, presigned.ExpiresAt, revision.Id);
        }
        catch
        {
            await quotas.RecordAsync(tenantId, QuotaResource.StorageBytes, -cmd.SizeBytes, CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
    }
}
