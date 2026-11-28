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
using Microsoft.Extensions.Options;

namespace FSH.Modules.Files.Features.v1.RequestUploadUrl;

public sealed class RequestUploadUrlCommandHandler(
    FilesDbContext db,
    IStorageService storage,
    FileAccessPolicyRegistry policies,
    IQuotaService quotas,
    ICurrentUser currentUser,
    IOptions<FilesOptions> options)
    : ICommandHandler<RequestUploadUrlCommand, PresignedUploadResponse>
{
    public async ValueTask<PresignedUploadResponse> Handle(RequestUploadUrlCommand cmd, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var tenantId = currentUser.GetTenant() ?? throw new UnauthorizedException("invalid tenant")
            .Localized("Error.InvalidTenant");
        var userId = currentUser.GetUserId();
        if (userId == Guid.Empty)
        {
            throw new UnauthorizedException("no current user").Localized("Error.NoCurrentUser");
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

        var policy = policies.Resolve(cmd.OwnerType)
            ?? throw new ForbiddenException($"No file access policy registered for owner type '{cmd.OwnerType}'.")
                .Localized<FilesResources>("Files.NoPolicyForOwnerType", cmd.OwnerType);
        if (!await policy.CanAttachAsync(cmd.OwnerId, userId.ToString(), cancellationToken).ConfigureAwait(false))
        {
            throw new ForbiddenException("Not allowed to attach files to this owner.")
                .Localized<FilesResources>("Files.NotAllowedToAttach");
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

        var id = Guid.CreateVersion7();
        var revisionId = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        var finalKey = StorageKeyBuilder.BuildFinal(
            tenantId, cmd.OwnerType, id, revisionId, cmd.FileName, now, cmd.Visibility);
        var stagingKey = StorageKeyBuilder.BuildStaging(
            tenantId, cmd.OwnerType, id, revisionId, cmd.FileName, now, cmd.Visibility);
        try
        {
            var ttl = TimeSpan.FromMinutes(options.Value.UploadUrlTtlMinutes);
            var presigned = await storage.GenerateUploadUrlAsync(
                stagingKey, cmd.ContentType, category.MaxBytes, ttl, cancellationToken).ConfigureAwait(false);
            var deadline = now.Add(ttl);
            var asset = FileAsset.CreatePending(
                id, cmd.OwnerType, cmd.OwnerId, cmd.FileName, StorageKeyBuilder.Sanitize(cmd.FileName),
                cmd.ContentType, cmd.SizeBytes, finalKey, cmd.Visibility, userId.ToString(), deadline);
            var revision = FileRevision.CreatePending(
                revisionId, id, cmd.FileName, cmd.ContentType, cmd.SizeBytes, stagingKey,
                FileRevisionSource.InitialUpload, userId.ToString(), deadline, cmd.SizeBytes);
            asset.AddRevision(revision);
            db.FileAssets.Add(asset);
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
