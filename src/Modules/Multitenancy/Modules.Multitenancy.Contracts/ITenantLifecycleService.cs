using FSH.Framework.Shared.Persistence;
using FSH.Modules.Multitenancy.Contracts.Dtos;
using FSH.Modules.Multitenancy.Contracts.v1.GetTenants;

namespace FSH.Modules.Multitenancy.Contracts;

/// <summary>
/// PLATFORM plane (SaaS vendor control plane): tenant lifecycle — create, activate/deactivate,
/// renew and validity adjustments, plus the paginated operator list. Implemented only by
/// <c>Modules.Multitenancy.Management</c>, so a private/on-prem host ships zero implementation of
/// this interface (and zero code that references it).
/// </summary>
public interface ITenantLifecycleService
{
    Task<PagedResponse<TenantDto>> GetAllAsync(GetTenantsQuery query, CancellationToken cancellationToken);

    Task<string> CreateAsync(string id, string name, string? connectionString, string adminEmail, string? issuer, string planKey, DateTime validUpto, CancellationToken cancellationToken);

    Task<string> ActivateAsync(string id, CancellationToken cancellationToken);

    Task<string> DeactivateAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>
    /// Extends the tenant's validity by one plan term, stacking on remaining time (no backdating), and
    /// switches the tenant's plan when <paramref name="newPlanKey"/> differs. Returns the term window
    /// applied and whether the plan changed, so the caller can publish a matching renewal event.
    /// </summary>
    Task<(DateTime PeriodStartUtc, DateTime ValidUpto, bool PlanChanged)> RenewAsync(
        string id, string newPlanKey, int termMonths, CancellationToken cancellationToken = default);

    /// <summary>
    /// Operator override that sets the tenant's validity to an explicit date with no billing
    /// side-effect (no subscription, no invoice, no renewal event) — for comps, support extensions,
    /// or immediate expiry. Unlike <see cref="RenewAsync"/> this may move the date backward. Returns
    /// the applied <c>ValidUpto</c> (UTC).
    /// </summary>
    Task<DateTime> AdjustValidityAsync(string id, DateTime validUpto, CancellationToken cancellationToken = default);
}
