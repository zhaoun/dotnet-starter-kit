using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services;
using FSH.Modules.Identity.Contracts.Services;
using Mediator;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Features.v1.Ai.GetAiUserModels;

/// <summary>
/// A user's saved model access plus the tenant's effective catalog to choose from. The user lookup is
/// tenant-filtered, so a foreign userId is a 404 rather than a cross-tenant read.
/// </summary>
public sealed class GetAiUserModelsQueryHandler(
    AiDbContext dbContext,
    IOptions<AiOptions> options,
    AiModelAccessService accessService,
    IUserService userService)
    : IQueryHandler<GetAiUserModelsQuery, AiUserModelsDto>
{
    public async ValueTask<AiUserModelsDto> Handle(GetAiUserModelsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        _ = await userService.GetAsync(query.UserId.ToString(), cancellationToken).ConfigureAwait(false);

        IReadOnlySet<string> tenantEffective = await accessService
            .GetTenantEffectiveModelsAsync(cancellationToken).ConfigureAwait(false);

        AiUserModelAccess? row = await dbContext.AiUserModelAccess
            .FirstOrDefaultAsync(a => a.UserId == query.UserId, cancellationToken).ConfigureAwait(false);

        return BuildDto(options.Value, tenantEffective, row);
    }

    internal static AiUserModelsDto BuildDto(
        AiOptions settings,
        IReadOnlySet<string> tenantEffective,
        AiUserModelAccess? row)
    {
        List<AiModelCatalogItemDto> catalog = settings.Models
            .Where(entry => tenantEffective.Contains(entry.Key))
            .OrderBy(entry => entry.Value.DisplayName ?? entry.Key, StringComparer.Ordinal)
            .Select(entry => new AiModelCatalogItemDto(
                entry.Key,
                string.IsNullOrWhiteSpace(entry.Value.DisplayName) ? entry.Key : entry.Value.DisplayName,
                settings.IsConfigured(entry.Key)))
            .ToList();

        IEnumerable<string> saved = row is null ? tenantEffective : row.GetAllowedModels();
        IReadOnlyList<string> allowed = saved
            .Where(tenantEffective.Contains)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

        return new AiUserModelsDto(allowed, row is null, catalog);
    }
}