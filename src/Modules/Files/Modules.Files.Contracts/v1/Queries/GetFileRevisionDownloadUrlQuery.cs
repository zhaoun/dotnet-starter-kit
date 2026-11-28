using FSH.Modules.Files.Contracts.v1.DTOs;
using Mediator;

namespace FSH.Modules.Files.Contracts.v1.Queries;

public sealed record GetFileRevisionDownloadUrlQuery(Guid FileAssetId, Guid RevisionId, bool Inline = false)
    : IQuery<PresignedDownloadResponse>;
