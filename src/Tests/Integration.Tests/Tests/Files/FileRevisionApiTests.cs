using System.Net.Http.Headers;
using System.Security.Cryptography;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Files.Contracts.v1.DTOs;
using Integration.Tests.Infrastructure;
using Integration.Tests.Infrastructure.Extensions;
using Shouldly;

namespace Integration.Tests.Tests.Files;

[Collection(FshCollectionDefinition.Name)]
public sealed class FileRevisionApiTests
{
    private const string FilesBasePath = "/api/v1/files";
    private readonly AuthHelper _auth;

    public FileRevisionApiTests(FshWebApplicationFactory factory)
    {
        _auth = new AuthHelper(factory);
    }

    [Fact]
    public async Task ReplaceAndRestore_Should_KeepAssetId_And_AppendImmutableVersions()
    {
        using var client = await _auth.CreateRootAdminClientAsync();
        var first = await UploadAndFinalizeAsync(client, 128);
        using var initialMetadata = await client.GetAsync($"{FilesBasePath}/{first.AssetId}");
        initialMetadata.EnsureSuccessStatusCode();
        var initialDto = await initialMetadata.DeserializeAsync<FileAssetDto>();
        initialDto.CurrentVersionNumber.ShouldBe(1);

        using var replacement = await client.PostAsJsonAsync($"{FilesBasePath}/{first.AssetId}/revisions/upload-url", new
        {
            fileName = "report-v2.pdf",
            contentType = "application/pdf",
            sizeBytes = 256,
            category = "Document",
            note = "Updated report"
        });
        replacement.EnsureSuccessStatusCode();
        var presigned = await replacement.DeserializeAsync<PresignedUploadResponse>();
        presigned.RevisionId.ShouldNotBe(Guid.Empty);
        await PutAsync(presigned.UploadUrl, "application/pdf", 256);
        using var finalize = await client.PostAsync(
            $"{FilesBasePath}/{first.AssetId}/revisions/{presigned.RevisionId}/finalize", null);
        finalize.EnsureSuccessStatusCode();
        var replaced = await finalize.DeserializeAsync<FileAssetDto>();
        replaced.Id.ShouldBe(first.AssetId);
        replaced.CurrentVersionNumber.ShouldBe(2);

        using var history = await client.GetAsync($"{FilesBasePath}/{first.AssetId}/revisions?pageNumber=1&pageSize=20");
        history.EnsureSuccessStatusCode();
        var revisions = await history.DeserializeAsync<PagedResponse<FileRevisionDto>>();
        revisions.TotalCount.ShouldBe(2);
        revisions.Items.Single(r => r.VersionNumber == 1).Id.ShouldBe(first.RevisionId);

        using var restore = await client.PostAsJsonAsync(
            $"{FilesBasePath}/{first.AssetId}/revisions/{first.RevisionId}/restore", new { note = "Revert" });
        restore.EnsureSuccessStatusCode();
        var restored = await restore.DeserializeAsync<FileAssetDto>();
        restored.Id.ShouldBe(first.AssetId);
        restored.CurrentVersionNumber.ShouldBe(3);
    }

    private static async Task<(Guid AssetId, Guid RevisionId)> UploadAndFinalizeAsync(HttpClient client, int sizeBytes)
    {
        using var response = await client.PostAsJsonAsync($"{FilesBasePath}/upload-url", new
        {
            ownerType = "MyFiles",
            ownerId = (Guid?)null,
            fileName = "report.pdf",
            contentType = "application/pdf",
            sizeBytes,
            visibility = 1,
            category = "Document"
        });
        response.EnsureSuccessStatusCode();
        var presigned = await response.DeserializeAsync<PresignedUploadResponse>();
        await PutAsync(presigned.UploadUrl, "application/pdf", sizeBytes);
        using var finalize = await client.PostAsync($"{FilesBasePath}/{presigned.FileAssetId}/finalize", null);
        finalize.EnsureSuccessStatusCode();
        return (presigned.FileAssetId, presigned.RevisionId);
    }

    private static async Task PutAsync(Uri url, string contentType, int sizeBytes)
    {
        byte[] bytes = new byte[sizeBytes];
        RandomNumberGenerator.Fill(bytes);
        using var raw = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Put, url)
        {
            Content = new ByteArrayContent(bytes)
            {
                Headers = { ContentType = new MediaTypeHeaderValue(contentType) }
            }
        };
        using var response = await raw.SendAsync(request);
        response.EnsureSuccessStatusCode();
    }
}
