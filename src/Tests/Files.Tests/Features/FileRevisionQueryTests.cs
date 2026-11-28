using FSH.Framework.Core.Context;
using FSH.Framework.Storage.Services;
using FSH.Modules.Files;
using FSH.Modules.Files.Contracts;
using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Contracts.v1.Queries;
using FSH.Modules.Files.Domain;
using FSH.Modules.Files.Features.v1.GetFileRevisionDownloadUrl;
using FSH.Modules.Files.Features.v1.ListFileRevisions;
using FSH.Modules.Files.Services;
using Files.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;

namespace Files.Tests.Features;

public sealed class FileRevisionQueryTests
{
    [Fact]
    public async Task ListFileRevisions_Should_HideAnotherTenantsHistory()
    {
        var harness = new FilesTestHarness();
        var seeded = await SeedAsync(harness);
        var assetId = seeded.AssetId;
        var policy = ReadPolicy();
        var user = CurrentUser();
        await using var db = harness.CreateContext(FilesTestHarness.TenantB);
        var sut = new ListFileRevisionsQueryHandler(db, new FileAccessPolicyRegistry([policy]), user);

        var error = await Should.ThrowAsync<FSH.Framework.Core.Exceptions.NotFoundException>(
            () => sut.Handle(new ListFileRevisionsQuery(assetId), CancellationToken.None).AsTask());

        error.ShouldNotBeNull();
    }

    [Fact]
    public async Task GetFileRevisionDownloadUrl_Should_UseTheRequestedHistoricalKey()
    {
        var harness = new FilesTestHarness();
        var (assetId, firstRevisionId) = await SeedAsync(harness);
        var policy = ReadPolicy();
        var user = CurrentUser();
        var storage = Substitute.For<IStorageService>();
        storage.GenerateDownloadUrlAsync(
                "public/final/first.pdf", Arg.Any<TimeSpan>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(new Uri("https://files.example/first.pdf"));
        await using var db = harness.CreateContext();
        var sut = new GetFileRevisionDownloadUrlQueryHandler(
            db, storage, new FileAccessPolicyRegistry([policy]), user,
            Options.Create(new FilesOptions()));

        var response = await sut.Handle(
            new GetFileRevisionDownloadUrlQuery(assetId, firstRevisionId), CancellationToken.None);

        response.Url.AbsoluteUri.ShouldBe("https://files.example/first.pdf");
        await storage.Received(1).GenerateDownloadUrlAsync(
            "public/final/first.pdf", Arg.Any<TimeSpan>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
    }

    private static IFileAccessPolicy ReadPolicy()
    {
        var policy = Substitute.For<IFileAccessPolicy>();
        policy.OwnerType.Returns("MyFiles");
        policy.CanReadAsync(Arg.Any<FileAccessContext>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(true);
        return policy;
    }

    private static ICurrentUser CurrentUser()
    {
        var user = Substitute.For<ICurrentUser>();
        user.GetUserId().Returns(Guid.Parse("00000000-0000-0000-0000-000000000001"));
        user.GetTenant().Returns(FilesTestHarness.TenantA);
        return user;
    }

    private static async Task<(Guid AssetId, Guid FirstRevisionId)> SeedAsync(FilesTestHarness harness)
    {
        await using var db = harness.CreateContext();
        var asset = FileAsset.CreatePending(
            Guid.CreateVersion7(), "MyFiles", null, "report.pdf", "report.pdf", "application/pdf",
            100, "public/final/second.pdf", Visibility.Public, "user-1", DateTimeOffset.UtcNow.AddMinutes(15));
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
        return (asset.Id, first.Id);
    }
}
