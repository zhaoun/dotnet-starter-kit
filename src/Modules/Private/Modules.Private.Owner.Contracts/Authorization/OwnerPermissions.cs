using FSH.Framework.Shared.Constants;

namespace FSH.Modules.Private.Owner.Contracts.Authorization;

/// <summary>
/// Permissions of the private/on-prem Owner console. Registered by <c>OwnerModule.ConfigureServices</c>,
/// so a SaaS build — which never loads this assembly — does not advertise them either.
///
/// <para>
/// Everything this surface exposes is read-only diagnostics. Sandbox monitoring is Owner-only rather
/// than basic because it exposes deployment inventory; there is no manage action until an endpoint needs one.
/// </para>
/// </summary>
public static class OwnerPermissions
{
    public static class System
    {
        public const string Resource = nameof(System);
        public const string View = $"Permissions.{Resource}.View";
        public const string SandboxView = $"Permissions.{Resource}.Sandbox.View";
        public const string AiExtensionsManage = $"Permissions.{Resource}.AiExtensions.Manage";
    }

    public static IReadOnlyList<FshPermission> All { get; } =
    [
        new("View Deployment Diagnostics", ActionConstants.View, System.Resource, IsBasic: true),
        new("View Local Sandbox Monitoring", "Sandbox.View", System.Resource),
        new("Manage Local AI Extensions", "AiExtensions.Manage", System.Resource),
    ];
}
