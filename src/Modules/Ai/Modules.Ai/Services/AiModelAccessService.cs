using FSH.Framework.Core.Context;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services;

/// <summary>
/// Resolves effective model access: platform catalog ∩ tenant row ∩ user row. A missing row inherits
/// the parent set; a saved empty list denies everything. Shared by the model catalog, the
/// create/send paths and the access validators so they cannot disagree about who may use what.
/// DB rows win over the config <c>Ai:Tenants</c> section, which stays as the no-UI fallback.
/// Public because the public handlers/validators inject it; it is not a cross-module contract.
/// </summary>
public sealed class AiModelAccessService(
    AiDbContext dbContext,
    ICurrentUser currentUser,
    IOptions<AiOptions> options)
{
    public async ValueTask<AiModelAccess> ResolveForCurrentUserAsync(CancellationToken cancellationToken = default)
    {
        AiOptions settings = options.Value;

        AiTenantModelSettings? tenantRow = await dbContext.AiTenantModelSettings
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        Guid userId = currentUser.GetUserId();
        AiUserModelAccess? userRow = userId == Guid.Empty
            ? null
            : await dbContext.AiUserModelAccess
                .FirstOrDefaultAsync(a => a.UserId == userId, cancellationToken).ConfigureAwait(false);

        HashSet<string>? tenantSet = tenantRow is null
            ? null
            : new HashSet<string>(tenantRow.GetAllowedModels(), StringComparer.OrdinalIgnoreCase);
        HashSet<string>? userSet = userRow is null
            ? null
            : new HashSet<string>(userRow.GetAllowedModels(), StringComparer.OrdinalIgnoreCase);

        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string catalogId in settings.Models.Keys)
        {
            if (tenantSet is not null && !tenantSet.Contains(catalogId))
            {
                continue;
            }

            if (userSet is not null && !userSet.Contains(catalogId))
            {
                continue;
            }

            allowed.Add(catalogId);
        }

        string? tenantId = currentUser.GetTenant();
        string? defaultModel = FirstUsable(tenantRow?.DefaultModel, allowed, settings)
            ?? FirstUsable(settings.ResolveTenant(tenantId)?.DefaultModel, allowed, settings)
            ?? FirstUsable(settings.DefaultModel, allowed, settings);

        return new AiModelAccess(allowed, defaultModel);
    }

    /// <summary>
    /// The tenant's effective set: catalog keys narrowed by the tenant row, or every catalog key when
    /// no row exists. The boundary a tenant admin may grant to users.
    /// </summary>
    public async ValueTask<IReadOnlySet<string>> GetTenantEffectiveModelsAsync(CancellationToken cancellationToken = default)
    {
        AiTenantModelSettings? tenantRow = await dbContext.AiTenantModelSettings
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);

        IEnumerable<string> keys = options.Value.Models.Keys;
        if (tenantRow is not null)
        {
            var saved = new HashSet<string>(tenantRow.GetAllowedModels(), StringComparer.OrdinalIgnoreCase);
            keys = keys.Where(saved.Contains);
        }

        return new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the current user may explicitly choose this model. A blank id means "no explicit
    /// choice" and passes; a real id must be in the effective set and fully configured.
    /// </summary>
    public async ValueTask<bool> IsModelAllowedAsync(string? modelId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return true;
        }

        AiModelAccess access = await ResolveForCurrentUserAsync(cancellationToken).ConfigureAwait(false);
        return access.AllowedModelIds.Contains(modelId) && options.Value.IsConfigured(modelId);
    }

    private static string? FirstUsable(string? candidate, IReadOnlySet<string> allowed, AiOptions settings) =>
        !string.IsNullOrWhiteSpace(candidate) && allowed.Contains(candidate) && settings.IsConfigured(candidate)
            ? candidate
            : null;
}