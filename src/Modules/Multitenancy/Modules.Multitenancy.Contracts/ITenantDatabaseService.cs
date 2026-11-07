using FSH.Framework.Shared.Multitenancy;

namespace FSH.Modules.Multitenancy.Contracts;

/// <summary>
/// CORE plane: the per-tenant database drive used by the DbMigrator. A tenant may have its own
/// connection string; these two operations migrate and seed that tenant's schema. They belong to
/// core because an on-prem deployment still has tenants and still has to migrate them — it just
/// has no vendor control plane deciding when.
/// </summary>
public interface ITenantDatabaseService
{
    Task MigrateTenantAsync(AppTenantInfo tenant, CancellationToken cancellationToken);

    Task SeedTenantAsync(AppTenantInfo tenant, CancellationToken cancellationToken);
}
