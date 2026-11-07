using FSH.Framework.Shared.Constants;

namespace FSH.Modules.Multitenancy.Management.Authorization;

/// <summary>
/// SaaS-platform-scoped permissions held only by the SuperAdmin (root tenant Admin role).
/// Tagged <c>IsRoot=true</c>, which means <see cref="PermissionConstants.Admin"/> filters them
/// out for non-root tenants and <see cref="PermissionConstants.Root"/> picks them up for the
/// root tenant. These gate cross-tenant operations: managing tenants, plans, system-wide
/// audits, and the platform impersonation pathway.
///
/// Owned by the Multitenancy management slice, not by <see cref="SystemPermissions"/>, so the
/// private/on-prem binary never carries them. <c>MultitenancyManagementModule</c> registers
/// <see cref="All"/> in its <c>ConfigureServices</c>, and only the SaaS host loads that module.
/// </summary>
public static class PlatformPermissions
{
    public static class Platform
    {
        public const string Tenants = $"{nameof(Platform)}.Tenants";
        public const string Plans = $"{nameof(Platform)}.Plans";
        public const string Subscriptions = $"{nameof(Platform)}.Subscriptions";
        public const string Invoices = $"{nameof(Platform)}.Invoices";
        public const string Webhooks = $"{nameof(Platform)}.Webhooks";
        public const string Audits = $"{nameof(Platform)}.Audits";
        public const string Users = $"{nameof(Platform)}.Users";
    }

    public static IReadOnlyList<FshPermission> All { get; } =
    [
        // Platform · cross-tenant — SuperAdmin only.
        new("View All Tenants",          ActionConstants.View,   Platform.Tenants,       IsRoot: true),
        new("Create Tenants",            ActionConstants.Create, Platform.Tenants,       IsRoot: true),
        new("Update Tenants",            ActionConstants.Update, Platform.Tenants,       IsRoot: true),
        new("Suspend Tenants",           "Suspend",              Platform.Tenants,       IsRoot: true),
        new("Delete Tenants",            ActionConstants.Delete, Platform.Tenants,       IsRoot: true),

        new("Manage Plans",              "Manage",               Platform.Plans,         IsRoot: true),
        new("Manage Subscriptions",      "Manage",               Platform.Subscriptions, IsRoot: true),
        new("Admin All Invoices",        "Admin",                Platform.Invoices,      IsRoot: true),
        new("Admin All Webhooks",        "Admin",                Platform.Webhooks,      IsRoot: true),

        new("View Cross-Tenant Audits",  "ViewAll",              Platform.Audits,        IsRoot: true),
        new("Cross-Tenant Impersonate",  "Impersonate",          Platform.Users,         IsRoot: true),
    ];
}
