using FSH.Framework.Eventing.Abstractions;
using FSH.Framework.Quota;
using FSH.Framework.Shared.Quota;
using FSH.Framework.Shared.Storage;
using FSH.Framework.Storage.Services;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using FSH.Modules.Files.Services;
using Files.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Files.Tests.Services;

public sealed class FileRevisionPublisherTests
{
    [Fact]
    public async Task PublishAsync_Should_KeepAssetId_And_PublishImmutableVersion()
    {
        var harness = new FilesTestHarness();
        var storage = Substitute.For<IStorageService>();
        var scanner = Substitute.For<IFileScanner>();
        var quotas = Substitute.For<IQuotaService>();
        var outbox = Substitute.For<IOutboxWriter>();
        const string stagingKey = "public/tenants/t/myfiles/asset/staging/revision/report.pdf";
        const string finalKey = "public/tenants/t/myfiles/asset/revisions/revision/report.pdf";
        storage.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);
        storage.HeadObjectAsync(stagingKey, Arg.Any<CancellationToken>()).Returns(
            new StoredObjectMetadata(100, "application/pdf", DateTimeOffset.UtcNow, null));
        scanner.ScanAsync(stagingKey, Arg.Any<CancellationToken>()).Returns(ScanStatus.Clean);
        quotas.CheckAndRecordAsync(Arg.Any<string>(), QuotaResource.StorageBytes, Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(QuotaCheckResult.Unlimited(QuotaResource.StorageBytes, 100));

        Guid assetId;
        Guid revisionId;
        await using (var db = harness.CreateContext())
        {
            var asset = FileAsset.CreatePending(
                Guid.CreateVersion7(), "MyFiles", null, "report.pdf", "report.pdf", "application/pdf",
                100, finalKey, Visibility.Public, "user-1", DateTimeOffset.UtcNow.AddMinutes(15));
            var revision = FileRevision.CreatePending(
                Guid.CreateVersion7(), asset.Id, "report.pdf", "application/pdf", 100, stagingKey,
                FileRevisionSource.InitialUpload, "user-1", asset.UploadDeadline!.Value, 100);
            asset.AddRevision(revision);
            db.FileAssets.Add(asset);
            db.FileRevisions.Add(revision);
            await db.SaveChangesAsync();
            assetId = asset.Id;
            revisionId = revision.Id;
        }

        await using var publishDb = harness.CreateContext();
        var sut = new FileRevisionPublisher(
            publishDb, storage, scanner, quotas, outbox, harness.TenantAccessor,
            NullLogger<FileRevisionPublisher>.Instance);
        var dto = await sut.PublishAsync(assetId, revisionId, FilesTestHarness.TenantA, "user-1");

        dto.Id.ShouldBe(assetId);
        dto.CurrentRevisionId.ShouldBe(revisionId);
        dto.CurrentVersionNumber.ShouldBe(1);
        dto.SizeBytes.ShouldBe(100);
        await storage.Received(1).CopyAsync(stagingKey, finalKey, Arg.Any<CancellationToken>());
        await storage.Received(1).RemoveAsync(stagingKey, Arg.Any<CancellationToken>());
        await using var verify = harness.CreateContext();
        var published = await verify.FileRevisions.SingleAsync(r => r.Id == revisionId);
        published.Status.ShouldBe(FileRevisionStatus.Available);
        published.StorageKey.ShouldBe(finalKey);
        published.StagingStorageKey.ShouldBeNull();
    }

    [Fact]
    public async Task RestoreAsync_Should_CreateNewVersion_WithoutCopyingBytes()
    {
        var harness = new FilesTestHarness();
        var storage = Substitute.For<IStorageService>();
        var scanner = Substitute.For<IFileScanner>();
        var quotas = Substitute.For<IQuotaService>();
        var outbox = Substitute.For<IOutboxWriter>();
        Guid assetId;
        Guid firstRevisionId;
        await using (var db = harness.CreateContext())
        {
            var asset = FileAsset.CreatePending(
                Guid.CreateVersion7(), "MyFiles", null, "report.pdf", "report.pdf", "application/pdf",
                100, "public/final/first.pdf", Visibility.Public, "user-1", DateTimeOffset.UtcNow.AddMinutes(15));
            var first = FileRevision.CreatePending(
                Guid.CreateVersion7(), asset.Id, "report.pdf", "application/pdf", 100, "public/staging/first.pdf",
                FileRevisionSource.InitialUpload, "user-1", asset.UploadDeadline!.Value, 100);
            asset.AddRevision(first);
            first.Publish(1, "public/final/first.pdf", 100, ScanStatus.Clean);
            asset.ApplyCurrentRevision(first);
            var second = FileRevision.CreatePending(
                Guid.CreateVersion7(), asset.Id, "report-v2.pdf", "application/pdf", 120, "public/staging/second.pdf",
                FileRevisionSource.Replacement, "user-1", DateTimeOffset.UtcNow.AddMinutes(15), 120);
            asset.AddRevision(second);
            second.Publish(2, "public/final/second.pdf", 120, ScanStatus.Clean);
            asset.ApplyCurrentRevision(second);
            db.FileAssets.Add(asset);
            db.FileRevisions.AddRange(first, second);
            await db.SaveChangesAsync();
            assetId = asset.Id;
            firstRevisionId = first.Id;
        }

        await using var restoreDb = harness.CreateContext();
        var sut = new FileRevisionPublisher(
            restoreDb, storage, scanner, quotas, outbox, harness.TenantAccessor,
            NullLogger<FileRevisionPublisher>.Instance);
        var dto = await sut.RestoreAsync(assetId, firstRevisionId, "user-1", "Revert");

        dto.Id.ShouldBe(assetId);
        dto.CurrentVersionNumber.ShouldBe(3);
        await storage.DidNotReceive().CopyAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
        await quotas.DidNotReceive().RecordAsync(
            Arg.Any<string>(), QuotaResource.StorageBytes, Arg.Any<long>(), Arg.Any<CancellationToken>());
        await using var verify = harness.CreateContext();
        var revisions = await verify.FileRevisions.Where(r => r.FileAssetId == assetId).ToListAsync();
        revisions.Count.ShouldBe(3);
        revisions.Single(r => r.VersionNumber == 3).RestoredFromRevisionId.ShouldBe(firstRevisionId);
    }
}
