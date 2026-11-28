using FSH.Modules.Auditing.Contracts;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using Files.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace Files.Tests.Domain;

public sealed class FileRevisionTests
{
    private static FileAsset NewAsset()
    {
        var asset = FileAsset.CreatePending(
            Guid.CreateVersion7(), "MyFiles", null, "report.pdf", "report.pdf", "application/pdf",
            100, "public/tenants/t/myfiles/2026/01/asset/revisions/current/report.pdf", Visibility.Public,
            "user-1", DateTimeOffset.UtcNow.AddMinutes(15));
        return asset;
    }

    private static FileRevision NewPending(FileAsset asset, long reservedBytes = 100) => FileRevision.CreatePending(
        Guid.CreateVersion7(), asset.Id, "report.pdf", "application/pdf", 100,
        "public/tenants/t/myfiles/2026/01/asset/staging/pending/report.pdf",
        FileRevisionSource.InitialUpload, "user-1", DateTimeOffset.UtcNow.AddMinutes(15), reservedBytes);

    #region Happy Path

    [Fact]
    public void CreatePending_Should_ReserveQuota_Without_AllocatingAVersionNumber()
    {
        var revision = NewPending(NewAsset());

        revision.Status.ShouldBe(FileRevisionStatus.PendingUpload);
        revision.VersionNumber.ShouldBeNull();
        revision.StorageKey.ShouldBeNull();
        revision.ReservedBytes.ShouldBe(100);
        revision.UploadDeadline.ShouldNotBeNull();
    }

    [Fact]
    public void Publish_Should_AssignVersion_And_PreserveStagingCleanupState()
    {
        var revision = NewPending(NewAsset());
        var stagingKey = revision.StagingStorageKey;

        revision.Publish(1, "public/final/report.pdf", 80, ScanStatus.Clean);

        revision.VersionNumber.ShouldBe(1);
        revision.StorageKey.ShouldBe("public/final/report.pdf");
        revision.SizeBytes.ShouldBe(80);
        revision.Status.ShouldBe(FileRevisionStatus.Available);
        revision.StagingStorageKey.ShouldBe(stagingKey);
        revision.ReservedBytes.ShouldBe(0);
        revision.UploadDeadline.ShouldBeNull();
    }

    [Fact]
    public void ApplyCurrentRevision_Should_UpdateSnapshot_AndPointer_Together()
    {
        var asset = NewAsset();
        var revision = NewPending(asset);
        asset.AddRevision(revision);
        revision.Publish(1, "public/final/report.pdf", 80, ScanStatus.Clean);

        asset.ApplyCurrentRevision(revision);

        asset.CurrentRevisionId.ShouldBe(revision.Id);
        asset.OriginalFileName.ShouldBe(revision.OriginalFileName);
        asset.ContentType.ShouldBe(revision.ContentType);
        asset.SizeBytes.ShouldBe(revision.SizeBytes);
        asset.StorageKey.ShouldBe(revision.StorageKey);
        asset.ScanStatus.ShouldBe(revision.ScanStatus);
        asset.Status.ShouldBe(FileAssetStatus.Available);
        asset.DomainEvents.ShouldHaveSingleItem();
    }

    [Fact]
    public void CreateRestored_Should_ReuseSourceObject_And_RecordLineage()
    {
        var source = NewPending(NewAsset());
        source.Publish(1, "public/final/report.pdf", 80, ScanStatus.Clean);

        var restored = FileRevision.CreateRestored(Guid.CreateVersion7(), source, 2, "user-2", "restore");

        restored.Source.ShouldBe(FileRevisionSource.Restore);
        restored.RestoredFromRevisionId.ShouldBe(source.Id);
        restored.StorageKey.ShouldBe(source.StorageKey);
        restored.SizeBytes.ShouldBe(source.SizeBytes);
        restored.VersionNumber.ShouldBe(2);
        restored.ReservedBytes.ShouldBe(0);
        restored.StagingStorageKey.ShouldBeNull();
        source.VersionNumber.ShouldBe(1);
    }

    [Fact]
    public void ReconcileReservation_Should_PersistActualBytes_ForRetryAfterDeleteFailure()
    {
        var revision = NewPending(NewAsset(), reservedBytes: 100);

        revision.ReconcileReservation(60);

        revision.ReservedBytes.ShouldBe(60);
        revision.Status.ShouldBe(FileRevisionStatus.PendingUpload);
    }

    #endregion

    #region Guards

    [Fact]
    public void Publish_Should_RejectASecondPublish()
    {
        var revision = NewPending(NewAsset());
        revision.Publish(1, "public/final/report.pdf", 80, ScanStatus.Clean);

        Should.Throw<InvalidOperationException>(() => revision.Publish(2, "public/other.pdf", 90, ScanStatus.Clean));
        revision.VersionNumber.ShouldBe(1);
        revision.StorageKey.ShouldBe("public/final/report.pdf");
    }

    [Fact]
    public void AddRevision_Should_RejectASecondPendingUpload()
    {
        var asset = NewAsset();
        asset.AddRevision(NewPending(asset));

        Should.Throw<InvalidOperationException>(() => asset.AddRevision(NewPending(asset)));
    }

    [Fact]
    public void ApplyCurrentRevision_Should_RejectARevisionFromAnotherAsset()
    {
        var asset = NewAsset();
        var other = NewPending(NewAsset());
        other.Publish(1, "public/final/other.pdf", 80, ScanStatus.Clean);

        Should.Throw<ArgumentException>(() => asset.ApplyCurrentRevision(other));
        asset.CurrentRevisionId.ShouldBeNull();
    }

    [Fact]
    public void CreateRestored_Should_RejectAnOverlongNote()
    {
        var source = NewPending(NewAsset());
        source.Publish(1, "public/final/report.pdf", 80, ScanStatus.Clean);

        Should.Throw<ArgumentOutOfRangeException>(() =>
            FileRevision.CreateRestored(Guid.CreateVersion7(), source, 2, "user-2", new string('x', 501)));
    }

    #endregion

    #region EF InMemory

    [Fact]
    public async Task SaveChanges_Should_PersistRevision_And_KeepTenantIsolationDefaultOn()
    {
        var harness = new FilesTestHarness();
        Guid assetId;
        Guid revisionId;
        await using (var db = harness.CreateContext(FilesTestHarness.TenantA))
        {
            var asset = NewAsset();
            var revision = NewPending(asset);
            asset.AddRevision(revision);
            revision.Publish(1, "public/final/report.pdf", 80, ScanStatus.Clean);
            asset.ApplyCurrentRevision(revision);
            db.FileAssets.Add(asset);
            await db.SaveChangesAsync();
            assetId = asset.Id;
            revisionId = revision.Id;
        }

        await using (var sameTenant = harness.CreateContext(FilesTestHarness.TenantA))
        {
            var asset = await sameTenant.FileAssets.SingleAsync();
            asset.CurrentRevisionId.ShouldBe(revisionId);
            (await sameTenant.FileRevisions.SingleAsync()).FileAssetId.ShouldBe(assetId);
        }

        await using (var otherTenant = harness.CreateContext(FilesTestHarness.TenantB))
        {
            (await otherTenant.FileAssets.AnyAsync()).ShouldBeFalse();
            (await otherTenant.FileRevisions.AnyAsync()).ShouldBeFalse();
            (await otherTenant.FileRevisions.IgnoreQueryFilters().AnyAsync()).ShouldBeTrue();
        }
    }

    [Fact]
    public void Model_Should_UseNonGeneratedIds_NonUniqueObjectKeys_And_RestrictRelationships()
    {
        var harness = new FilesTestHarness();
        using var db = harness.CreateContext();
        var revision = db.Model.FindEntityType(typeof(FileRevision)).ShouldNotBeNull();
        var asset = db.Model.FindEntityType(typeof(FileAsset)).ShouldNotBeNull();

        revision.FindProperty(nameof(FileRevision.Id))!.ValueGenerated.ShouldBe(Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never);
        revision.GetIndexes().Single(i => i.Properties.Select(p => p.Name).SequenceEqual(["TenantId", "StorageKey"]))
            .IsUnique.ShouldBeFalse();
        revision.GetIndexes().Single(i => i.Properties.Select(p => p.Name).SequenceEqual(["TenantId", "StagingStorageKey"]))
            .IsUnique.ShouldBeFalse();
        revision.GetForeignKeys().ShouldAllBe(f => f.DeleteBehavior == DeleteBehavior.Restrict);
        asset.GetForeignKeys().Single(f => f.Properties.Any(p => p.Name == nameof(FileAsset.CurrentRevisionId)))
            .DeleteBehavior.ShouldBe(DeleteBehavior.Restrict);
        typeof(IAuditExempt).IsAssignableFrom(typeof(FileRevision)).ShouldBeTrue();
    }

    #endregion
}
