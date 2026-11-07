using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Multitenancy.Contracts;
using FSH.Modules.Multitenancy.Contracts.Dtos;
using FSH.Modules.Multitenancy.Localization;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Multitenancy.Services;

/// <summary>
/// CORE half of the old <c>TenantService</c>: the read-only tenant catalog queries. Kept free of any
/// billing/provisioning dependency — only <see cref="TenantValidityOptions.GracePeriodDays"/> is read,
/// because the expiry badge itself is a core concept the tenant dashboard renders.
/// </summary>
public sealed class TenantQueryService : ITenantQueryService
{
    private readonly IMultiTenantStore<AppTenantInfo> _tenantStore;
    private readonly TimeProvider _timeProvider;
    private readonly TenantValidityOptions _validityOptions;

    public TenantQueryService(
        IMultiTenantStore<AppTenantInfo> tenantStore,
        TimeProvider timeProvider,
        IOptions<TenantValidityOptions> validityOptions)
    {
        ArgumentNullException.ThrowIfNull(tenantStore);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(validityOptions);
        _tenantStore = tenantStore;
        _timeProvider = timeProvider;
        _validityOptions = validityOptions.Value;
    }

    public async Task<bool> ExistsWithIdAsync(string id, CancellationToken cancellationToken = default) =>
        await _tenantStore.GetAsync(id).ConfigureAwait(false) is not null;

    public async Task<bool> ExistsWithNameAsync(string name, CancellationToken cancellationToken = default) =>
        (await _tenantStore.GetAllAsync().ConfigureAwait(false)).Any(t => t.Name == name);

    public async Task<TenantStatusDto> GetStatusAsync(string id, CancellationToken cancellationToken = default)
    {
        var tenant = await GetTenantInfoAsync(id, cancellationToken).ConfigureAwait(false);

        var graceEnds = tenant.ValidUpto.AddDays(_validityOptions.GracePeriodDays);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        string expiryState;
        if (now <= tenant.ValidUpto)
        {
            expiryState = "Active";
        }
        else if (now <= graceEnds)
        {
            expiryState = "InGrace";
        }
        else
        {
            expiryState = "Expired";
        }

        return new TenantStatusDto
        {
            Id = tenant.Id,
            Name = tenant.Name!,
            IsActive = tenant.IsActive,
            ValidUpto = tenant.ValidUpto,
            HasConnectionString = !string.IsNullOrWhiteSpace(tenant.ConnectionString),
            AdminEmail = tenant.AdminEmail,
            Issuer = tenant.Issuer,
            Plan = tenant.Plan,
            ExpiryState = expiryState,
            GraceEndsUtc = graceEnds
        };
    }

    private async Task<AppTenantInfo> GetTenantInfoAsync(string id, CancellationToken cancellationToken = default) =>
        await _tenantStore.GetAsync(id).ConfigureAwait(false)
            ?? throw new NotFoundException($"{typeof(AppTenantInfo).Name} {id} Not Found.")
                .Localized<MultitenancyResources>("Multitenancy.TenantNotFound", id);
}
