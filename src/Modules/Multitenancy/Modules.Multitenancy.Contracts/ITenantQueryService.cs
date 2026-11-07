using FSH.Modules.Multitenancy.Contracts.Dtos;

namespace FSH.Modules.Multitenancy.Contracts;

/// <summary>
/// CORE plane: read-only tenant catalog queries. Everything here answers "what is this tenant"
/// and is safe to ship in the private/on-prem edition — no billing, provisioning or lifecycle
/// side-effects.
/// </summary>
public interface ITenantQueryService
{
    Task<TenantStatusDto> GetStatusAsync(string id, CancellationToken cancellationToken = default);

    Task<bool> ExistsWithIdAsync(string id, CancellationToken cancellationToken = default);

    Task<bool> ExistsWithNameAsync(string name, CancellationToken cancellationToken = default);
}
