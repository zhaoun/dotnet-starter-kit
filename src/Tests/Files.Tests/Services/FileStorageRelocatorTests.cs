using FSH.Framework.Eventing.Abstractions;
using FSH.Framework.Storage.Services;
using FSH.Modules.Files.Contracts.Events;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using FSH.Modules.Files.Services;
using Files.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace Files.Tests.Services;

public sealed class FileStorageRelocatorTests
{
    [Fact]
    public async Task ApplyAsync_Should_MoveEveryDistinctRevisionKey_Once_AndUpdateCurrentSnapshot()
    {
        var harness = new FilesTestHarness();
        var storage = Substitute.For<IStorageService>();
        var outbox = Substitute.For<IOutboxWriter>();
        storage.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);
        await using var db = harness.CreateContext();
        var (asset, firstKey, secondKey) = await SeedWithHistoryAsync(db);
        var sut = new FileStorageRelocator(
            db, storage, outbox, harness.TenantAccessor, NullLogger<FileStorageRelocator>.Instance);
        var currentKey = asset.StorageKey;

        var changed = await sut.ApplyAsync(asset.Id, a =>
        {
            a.ChangeVisibility(Visibility.Private);
            return true;
        });

        changed.ShouldNotBeNull();
        changed.Visibility.ShouldBe(Visibility.Private);
        changed.StorageKey.ShouldBe(StorageKeyBuilder.ForVisibility(currentKey, Visibility.Private));
        await storage.Received(1).CopyAsync(firstKey,
            StorageKeyBuilder.ForVisibility(firstKey, Visibility.Private), Arg.Any<CancellationToken>());
        await storage.Received(1).CopyAsync(secondKey,
            StorageKeyBuilder.ForVisibility(secondKey, Visibility.Private), Arg.Any<CancellationToken>());
        await outbox.Received(2).AddAsync(
            Arg.Is<IIntegrationEvent>(e => e is FileStorageKeyChangedIntegrationEvent),
            Arg.Any<CancellationToken>());
        var revisions = await db.FileRevisions.ToListAsync();
        revisions.ShouldAllBe(r => r.StorageKey!.StartsWith("private/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DeleteIfUnreferencedAsync_Should_KeepAnObject_WhileARevisionReferencesIt()
    {
        var harness = new FilesTestHarness();
        var storage = Substitute.For<IStorageService>();
        var outbox = Substitute.For<IOutboxWriter>();
        await using var db = harness.CreateContext();
        var asset = FileAsset.CreatePending(
            Guid.CreateVersion7(), "MyFiles", null, "report.pdf", "report.pdf", "application/pdf",
            100, "public/final/report.pdf", Visibility.Public, "user-1", DateTimeOffset.UtcNow.AddMinutes(15));
        var revision = FileRevision.CreatePending(
            Guid.CreateVersion7(), asset.Id, "report.pdf", "application/pdf", 100, "public/staging/report.pdf",
            FileRevisionSource.InitialUpload, "user-1", DateTimeOffset.UtcNow.AddMinutes(15), 100);
        asset.AddRevision(revision);
        revision.Publish(1, "public/final/report.pdf", 100, ScanStatus.Clean);
        asset.ApplyCurrentRevision(revision);
        db.FileAssets.Add(asset);
        await db.SaveChangesAsync();
        var sut = new FileStorageRelocator(
            db, storage, outbox, harness.TenantAccessor, NullLogger<FileStorageRelocator>.Instance);

        await sut.DeleteIfUnreferencedAsync(asset.Id, "public/final/report.pdf");

        await storage.DidNotReceive().RemoveAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ApplyAsync_Should_KeepLegacySnapshotCompatibility_WhenNoRevisionsExist()
    {
        var harness = new FilesTestHarness();
        var storage = Substitute.For<IStorageService>();
        var outbox = Substitute.For<IOutboxWriter>();
        storage.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);
        await using var db = harness.CreateContext();
        var asset = FileAsset.CreatePending(
            Guid.CreateVersion7(), "MyFiles", null, "report.pdf", "report.pdf", "application/pdf",
            100, "tenants/t/myfiles/report.pdf", Visibility.Public, "user-1", DateTimeOffset.UtcNow.AddMinutes(15));
        asset.MarkAvailable(100, ScanStatus.Clean);
        db.FileAssets.Add(asset);
        await db.SaveChangesAsync();
        var sut = new FileStorageRelocator(
            db, storage, outbox, harness.TenantAccessor, NullLogger<FileStorageRelocator>.Instance);

        var relocated = await sut.ApplyAsync(asset.Id, a =>
        {
            a.ChangeVisibility(Visibility.Private);
            return true;
        });

        relocated!.StorageKey.ShouldBe("private/tenants/t/myfiles/report.pdf");
        await storage.Received(1).CopyAsync(
            "tenants/t/myfiles/report.pdf", "private/tenants/t/myfiles/report.pdf", Arg.Any<CancellationToken>());
    }

    private static async Task<(FileAsset Asset, string FirstKey, string SecondKey)> SeedWithHistoryAsync(FilesDbContext db)
    {
        const string firstKey = "public/tenants/t/myfiles/asset/revisions/first/report.pdf";
        const string secondKey = "public/tenants/t/myfiles/asset/revisions/second/report.pdf";
        var asset = FileAsset.CreatePending(
            Guid.CreateVersion7(), "MyFiles", null, "report.pdf", "report.pdf", "application/pdf",
            100, firstKey, Visibility.Public, "user-1", DateTimeOffset.UtcNow.AddMinutes(15));
        var first = FileRevision.CreatePending(
            Guid.CreateVersion7(), asset.Id, "report.pdf", "application/pdf", 100, "public/staging/first.pdf",
            FileRevisionSource.InitialUpload, "user-1", DateTimeOffset.UtcNow.AddMinutes(15), 100);
        asset.AddRevision(first);
        first.Publish(1, firstKey, 100, ScanStatus.Clean);
        asset.ApplyCurrentRevision(first);

        var second = FileRevision.CreatePending(
            Guid.CreateVersion7(), asset.Id, "report-v2.pdf", "application/pdf", 120, "public/staging/second.pdf",
            FileRevisionSource.Replacement, "user-1", DateTimeOffset.UtcNow.AddMinutes(15), 120);
        asset.AddRevision(second);
        second.Publish(2, secondKey, 120, ScanStatus.Clean);
        asset.ApplyCurrentRevision(second);

        var restored = FileRevision.CreateRestored(Guid.CreateVersion7(), first, 3, "user-1");
        asset.AddRevision(restored);
        asset.ApplyCurrentRevision(restored);
        db.FileAssets.Add(asset);
        await db.SaveChangesAsync();
        return (asset, firstKey, secondKey);
    }
}
