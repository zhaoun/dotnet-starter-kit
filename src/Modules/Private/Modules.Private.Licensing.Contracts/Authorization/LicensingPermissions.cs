using FSH.Framework.Shared.Constants;

namespace FSH.Modules.Private.Licensing.Contracts.Authorization;

/// <summary>
/// The permission catalog of the private/on-prem licensing surface. Registered by
/// <c>LicensingModule.ConfigureServices</c> — in the private edition this assembly is the only place
/// <c>Licensing.*</c> is declared, exactly as every other module registers its own set, and the
/// catalog a private deployment advertises is the union of the permission types it actually ships.
/// </summary>
public static class LicensingPermissions
{
    public static class License
    {
        public const string Resource = "Licensing";
        public const string View   = $"Permissions.{Resource}.View";
        public const string Import = $"Permissions.{Resource}.Import";
    }

    /// <summary>
    /// ActionConstants has no "Import" member, so — like Webhooks' "Test" — the action name is passed
    /// literally; the permission string is still built the same way by the FshPermission record itself.
    /// </summary>
    public static IReadOnlyList<FshPermission> All { get; } =
    [
        new("View License Status",     ActionConstants.View,   License.Resource, IsBasic: true),
        new("Import License Document", "Import",               License.Resource),
    ];
}
