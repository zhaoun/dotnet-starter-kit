namespace FSH.Framework.Shared.Constants;

/// <summary>
/// Edition-neutral system permissions that don't belong to a specific business module.
/// Registered automatically by every host during <c>AddHeroCore</c>, so the SaaS and the
/// private/on-prem editions both carry exactly this set. Cross-tenant, SaaS-only operator
/// permissions live in <c>PlatformPermissions</c> (Modules.Multitenancy.Management), which only
/// the SaaS platform set lives with the platform module that registers it.
/// </summary>
public static class SystemPermissions
{
    public static class Hangfire
    {
        public const string Resource = nameof(Hangfire);
        public const string View = $"Permissions.{Resource}.View";
    }

    public static class Dashboard
    {
        public const string Resource = nameof(Dashboard);
        public const string View = $"Permissions.{Resource}.View";
    }

    public static IReadOnlyList<FshPermission> All { get; } =
    [
        new("View Hangfire",  ActionConstants.View, Hangfire.Resource,  IsBasic: true),
        new("View Dashboard", ActionConstants.View, Dashboard.Resource, IsBasic: true),
    ];
}
