using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Persistence;
using FSH.Framework.Quota;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Shared.Quota;
using FSH.Framework.Storage.Services;
using FSH.Modules.Files;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Data;
using FSH.Modules.Files.Domain;
using FSH.Modules.Files.Jobs;
using Files.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Files.Tests.Jobs;

public sealed class FileRevisionPurgeJobTests
{
    [Fact]
    public async Task PurgeDeletedFilesJob_Should_RemoveAllDistinctObjects_WithoutManualQuotaRefund()
    {
        var harness = new FilesTestHarness();
        var storage = Substitute.For<IStorageService>();
        var quotas = Substitute.For<IQuotaService>();
        storage.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);
        var tenant = new AppTenantInfo(FilesTestHarness.TenantA, FilesTestHarness.TenantA);
        var tenantStore = Substitute.For<IMultiTenantStore<AppTenantInfo>>();
        tenantStore.GetAllAsync().Returns([tenant]);
        Guid assetId;
        const string firstKey = "public/final/first.pdf";
        const string secondKey = "public/final/second.pdf";
        await using (var db = harness.CreateContext(withAuditInterceptor: true))
        {
            var asset = await SeedPublishedAsync(db, firstKey, secondKey);
            await db.SaveChangesAsync();
            assetId = asset.Id;
            asset.MarkDeleted("user-1", DateTimeOffset.UtcNow);
            await db.SaveChangesAsync();
        }

        using var provider = CreateProvider(harness, tenantStore);
        var sut = new PurgeDeletedFilesJob(
            provider.GetRequiredService<IServiceScopeFactory>(), storage, quotas,
            Options.Create(new FilesOptions { SoftDeleteRetentionDays = -90 }),
            NullLogger<PurgeDeletedFilesJob>.Instance);

        await sut.RunAsync(CancellationToken.None);

        await storage.Received(1).RemoveAsync(firstKey, Arg.Any<CancellationToken>());
        await storage.Received(1).RemoveAsync(secondKey, Arg.Any<CancellationToken>());
        await quotas.DidNotReceive().RecordAsync(
            Arg.Any<string>(), Arg.Any<QuotaResource>(), Arg.Any<long>(), Arg.Any<CancellationToken>());
        await using var verify = harness.CreateContext();
        (await verify.FileAssets.IgnoreQueryFilters().AnyAsync(f => f.Id == assetId)).ShouldBeFalse();
        (await verify.FileRevisions.AnyAsync(r => r.FileAssetId == assetId)).ShouldBeFalse();
    }

    [Fact]
    public async Task PurgeOrphanedFilesJob_Should_ReconcileReservationOnce_AndRetryAfterDeleteFailure()
    {
        var harness = new FilesTestHarness();
        var storage = Substitute.For<IStorageService>();
        var quotas = Substitute.For<IQuotaService>();
        const string stagingKey = "public/staging/pending.pdf";
        storage.GetSizeAsync(stagingKey, Arg.Any<CancellationToken>()).Returns(60);
        storage.ExistsAsync(stagingKey, Arg.Any<CancellationToken>()).Returns(true);
        quotas.RecordAsync(Arg.Any<string>(), QuotaResource.StorageBytes, Arg.Any<long>(), Arg.Any<CancellationToken>())
            .Returns(0);
        var tenantStore = Substitute.For<IMultiTenantStore<AppTenantInfo>>();
        tenantStore.GetAllAsync().Returns([new AppTenantInfo(FilesTestHarness.TenantA, FilesTestHarness.TenantA)]);
        Guid assetId;
        Guid revisionId;
        await using (var db = harness.CreateContext())
        {
            var asset = FileAsset.CreatePending(
                Guid.CreateVersion7(), "MyFiles", null, "report.pdf", "report.pdf", "application/pdf",
                100, "public/final/pending.pdf", Visibility.Public, "user-1", DateTimeOffset.UtcNow.AddMinutes(-10));
            var revision = FileRevision.CreatePending(
                Guid.CreateVersion7(), asset.Id, "report.pdf", "application/pdf", 100, stagingKey,
                FileRevisionSource.InitialUpload, "user-1", asset.UploadDeadline!.Value, 100);
            asset.AddRevision(revision);
            db.FileAssets.Add(asset);
            await db.SaveChangesAsync();
            assetId = asset.Id;
            revisionId = revision.Id;
        }

        using var provider = CreateProvider(harness, tenantStore);
        var sut = new PurgeOrphanedFilesJob(
            provider.GetRequiredService<IServiceScopeFactory>(), storage, quotas,
            NullLogger<PurgeOrphanedFilesJob>.Instance);
        await sut.RunAsync(CancellationToken.None);

        await using (var db = harness.CreateContext())
        {
            (await db.FileAssets.IgnoreQueryFilters().AnyAsync(f => f.Id == assetId)).ShouldBeTrue();
            var retained = await db.FileRevisions.SingleAsync(r => r.Id == revisionId);
            retained.ReservedBytes.ShouldBe(60);
        }

        storage.ExistsAsync(stagingKey, Arg.Any<CancellationToken>()).Returns(false);
        await sut.RunAsync(CancellationToken.None);

        await quotas.Received(1).RecordAsync(
            FilesTestHarness.TenantA, QuotaResource.StorageBytes, -40, Arg.Any<CancellationToken>());
        await storage.Received(2).RemoveAsync(stagingKey, Arg.Any<CancellationToken>());
        await using var verify = harness.CreateContext();
        (await verify.FileAssets.IgnoreQueryFilters().AnyAsync(f => f.Id == assetId)).ShouldBeFalse();
        (await verify.FileRevisions.AnyAsync(r => r.Id == revisionId)).ShouldBeFalse();
    }

    [Fact]
    public async Task PurgeOrphanedFilesJob_Should_ClearPublishedStagingKey_AfterConfirmedDelete()
    {
        var harness = new FilesTestHarness();
        var storage = Substitute.For<IStorageService>();
        var quotas = Substitute.For<IQuotaService>();
        const string stagingKey = "public/staging/published.pdf";
        storage.ExistsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);
        var tenantStore = Substitute.For<IMultiTenantStore<AppTenantInfo>>();
        tenantStore.GetAllAsync().Returns([new AppTenantInfo(FilesTestHarness.TenantA, FilesTestHarness.TenantA)]);
        Guid revisionId;
        await using (var db = harness.CreateContext())
        {
            var asset = await SeedPublishedAsync(
                db, "public/final/published.pdf", "public/final/second.pdf", stagingKey);
            await db.SaveChangesAsync();
            revisionId = asset.Revisions.Single(r => r.StagingStorageKey == stagingKey).Id;
        }

        using var provider = CreateProvider(harness, tenantStore);
        var sut = new PurgeOrphanedFilesJob(
            provider.GetRequiredService<IServiceScopeFactory>(), storage, quotas,
            NullLogger<PurgeOrphanedFilesJob>.Instance);

        await sut.RunAsync(CancellationToken.None);

        await storage.Received(1).RemoveAsync(stagingKey, Arg.Any<CancellationToken>());
        await using var verify = harness.CreateContext();
        (await verify.FileRevisions.SingleAsync(r => r.Id == revisionId)).StagingStorageKey.ShouldBeNull();
    }

    private static ServiceProvider CreateProvider(FilesTestHarness harness, IMultiTenantStore<AppTenantInfo> tenantStore)
    {
        var services = new ServiceCollection();
        harness.AddFilesServices(services);
        services.AddSingleton(tenantStore);
        return services.BuildServiceProvider();
    }

    private static async Task<FileAsset> SeedPublishedAsync(
        FilesDbContext db, string firstKey, string secondKey, string? firstStagingKey = null)
    {
        var asset = FileAsset.CreatePending(
            Guid.CreateVersion7(), "MyFiles", null, "report.pdf", "report.pdf", "application/pdf",
            100, firstKey, Visibility.Public, "user-1", DateTimeOffset.UtcNow.AddMinutes(15));
        var first = FileRevision.CreatePending(
            Guid.CreateVersion7(), asset.Id, "report.pdf", "application/pdf", 100,
            firstStagingKey ?? "public/staging/first.pdf",
            FileRevisionSource.InitialUpload, "user-1", DateTimeOffset.UtcNow.AddMinutes(15), 100);
        asset.AddRevision(first);
        first.Publish(1, firstKey, 100, ScanStatus.Clean);
        asset.ApplyCurrentRevision(first);
        var second = FileRevision.CreatePending(
            Guid.CreateVersion7(), asset.Id, "report-v2.pdf", "application/pdf", 100, null,
            FileRevisionSource.Replacement, "user-1", DateTimeOffset.UtcNow.AddMinutes(15), 100);
        asset.AddRevision(second);
        second.Publish(2, secondKey, 100, ScanStatus.Clean);
        asset.ApplyCurrentRevision(second);
        db.FileAssets.Add(asset);
        return asset;
    }
}
