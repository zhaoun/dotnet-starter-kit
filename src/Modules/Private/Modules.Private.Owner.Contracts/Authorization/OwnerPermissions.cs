using FSH.Framework.Shared.Constants;

namespace FSH.Modules.Private.Owner.Contracts.Authorization;

/// <summary>
/// Permissions of the private/on-prem Owner console. Registered by <c>OwnerModule.ConfigureServices</c>,
/// so a SaaS build — which never loads this assembly — does not advertise them either.
///
/// <para>
/// One entry, deliberately: everything this surface exposes is read-only diagnostics, so there is no
/// "manage" action to gate yet. Adding a System.Manage permission before an endpoint needs it would put
/// an ungrantable name in the catalog, and the startup permission sync would then revoke nothing at all
/// while advertising a capability that does not exist.
/// </para>
/// </summary>
public static class OwnerPermissions
{
    public static class System
    {
        public const string Resource = nameof(System);
        public const string View = $"Permissions.{Resource}.View";
    }

    public static IReadOnlyList<FshPermission> All { get; } =
    [
        new("View Deployment Diagnostics", ActionConstants.View, System.Resource, IsBasic: true),
    ];
}
