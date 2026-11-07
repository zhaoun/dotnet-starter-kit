using FSH.Framework.Shared.Constants;

namespace FSH.Modules.Multitenancy.Contracts.Authorization;

public static class MultitenancyPermissions
{
    public static class Tenants
    {
        public const string Resource = nameof(Tenants);
        public const string View                = $"Permissions.{Resource}.View";
        public const string Create              = $"Permissions.{Resource}.Create";
        public const string Update              = $"Permissions.{Resource}.Update";
        public const string UpgradeSubscription = $"Permissions.{Resource}.UpgradeSubscription";
        public const string ViewTheme           = $"Permissions.{Resource}.ViewTheme";
        public const string UpdateTheme         = $"Permissions.{Resource}.UpdateTheme";
    }

    /// <summary>
    /// CORE plane: tenant theming only. Registered by <c>MultitenancyModule</c>, so it is present in
    /// every edition (SaaS and private/on-prem alike).
    /// </summary>
    public static IReadOnlyList<FshPermission> Core { get; } =
    [
        new("View Tenant Theme",          "ViewTheme",                         Tenants.Resource, IsBasic: true),
        new("Update Tenant Theme",        "UpdateTheme",                       Tenants.Resource),
    ];

    /// <summary>
    /// PLATFORM plane: the root-tenant (vendor operator) tenant-management set. Registered by
    /// <c>MultitenancyManagementModule</c>, which the private/on-prem host never loads.
    /// </summary>
    public static IReadOnlyList<FshPermission> Management { get; } =
    [
        new("View Tenants",               ActionConstants.View,                Tenants.Resource, IsRoot: true),
        new("Create Tenants",             ActionConstants.Create,              Tenants.Resource, IsRoot: true),
        new("Update Tenants",             ActionConstants.Update,              Tenants.Resource, IsRoot: true),
        new("Upgrade Tenant Subscription",ActionConstants.UpgradeSubscription, Tenants.Resource, IsRoot: true),
    ];

    /// <summary>
    /// The full set, kept in its historical order (management entries first, theme entries last) so
    /// the SaaS host registers the identical sequence it always did — <see cref="All"/> is only a
    /// convenience projection; the per-plane registrations are what the modules use.
    /// </summary>
    public static IReadOnlyList<FshPermission> All { get; } = [.. Management, .. Core];
}
