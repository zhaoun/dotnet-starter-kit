using FSH.Modules.Files.Contracts.v1.DTOs;
using FSH.Modules.Files.Services;

namespace Files.Tests.Services;

public sealed class FileRevisionStorageKeyBuilderTests
{
    [Fact]
    public void BuildStaging_Should_SeparatePendingBytes_FromTheFinalRevisionObject()
    {
        var assetId = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var revisionId = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var now = new DateTimeOffset(2026, 5, 12, 0, 0, 0, TimeSpan.Zero);

        var staging = StorageKeyBuilder.BuildStaging(
            "tenant-a", "MyFiles", assetId, revisionId, "report.pdf", now, Visibility.Private);
        var final = StorageKeyBuilder.BuildFinal(
            "tenant-a", "MyFiles", assetId, revisionId, "report.pdf", now, Visibility.Private);

        staging.ShouldBe("private/tenants/tenant-a/myfiles/2026/05/11111111222233334444555555555555/staging/aaaaaaaabbbbccccddddeeeeeeeeeeee/report.pdf");
        final.ShouldBe("private/tenants/tenant-a/myfiles/2026/05/11111111222233334444555555555555/revisions/aaaaaaaabbbbccccddddeeeeeeeeeeee/report.pdf");
        staging.ShouldNotBe(final);
    }

    [Fact]
    public void BuildFinal_Should_NeverUseTheBrowserWritableStagingSegment()
    {
        var key = StorageKeyBuilder.BuildFinal(
            "tenant-a", "Product", Guid.CreateVersion7(), Guid.CreateVersion7(), "shoe.png",
            DateTimeOffset.UtcNow, Visibility.Public);

        key.ShouldStartWith("public/tenants/tenant-a/product/");
        key.ShouldContain("/revisions/");
        key.ShouldNotContain("/staging/");
    }

    [Fact]
    public void BuildStaging_Should_RejectAnEmptyRevisionId()
    {
        Should.Throw<ArgumentException>(() => StorageKeyBuilder.BuildStaging(
            "tenant-a", "MyFiles", Guid.CreateVersion7(), Guid.Empty, "report.pdf",
            DateTimeOffset.UtcNow, Visibility.Private));
    }
}
