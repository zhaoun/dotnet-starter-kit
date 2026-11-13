using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiTenantModels;

/// <summary>
/// The tenant's saved model access plus the full platform catalog to choose from. No saved row means
/// the tenant inherits every catalog model. Runs under the request's tenant — the platform operator
/// scopes it to the target tenant via the tenant header.
/// </summary>
public sealed class GetAiTenantModelsQueryHandler(AiDbContext dbContext, IOptions<AiOptions> options)
    : IQueryHandler<GetAiTenantModelsQuery, AiTenantModelsDto>
{
    public async ValueTask<AiTenantModelsDto> Handle(GetAiTenantModelsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        AiOptions settings = options.Value;
        AiTenantModelSettings? row = await dbContext.AiTenantModelSettings
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        return BuildDto(settings, row);
    }

    internal static AiTenantModelsDto BuildDto(AiOptions settings, AiTenantModelSettings? row)
    {
        List<AiModelCatalogItemDto> catalog = settings.Models
            .OrderBy(entry => entry.Value.DisplayName ?? entry.Key, StringComparer.Ordinal)
            .Select(entry => new AiModelCatalogItemDto(
                entry.Key,
                string.IsNullOrWhiteSpace(entry.Value.DisplayName) ? entry.Key : entry.Value.DisplayName,
                settings.IsConfigured(entry.Key)))
            .ToList();

        IReadOnlyList<string> allowed = row is null
            ? catalog.Select(item => item.Id).ToList()
            : row.GetAllowedModels()
                .Where(id => settings.Models.ContainsKey(id))
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();

        return new AiTenantModelsDto(allowed, row?.DefaultModel, row is null, catalog);
    }
}