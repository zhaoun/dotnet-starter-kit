using FSH.Framework.Shared.Persistence;
using FSH.Modules.Files.Contracts.v1.DTOs;
using Mediator;

namespace FSH.Modules.Files.Contracts.v1.Queries;

public sealed record ListFileRevisionsQuery(Guid FileAssetId, int PageNumber = 1, int PageSize = 20)
    : IQuery<PagedResponse<FileRevisionDto>>;
