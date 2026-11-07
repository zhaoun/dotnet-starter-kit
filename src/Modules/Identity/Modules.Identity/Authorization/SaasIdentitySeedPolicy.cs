using FSH.Framework.Shared.Constants;

namespace FSH.Modules.Identity.Authorization;

/// <summary>
/// The SaaS seed shape: <c>Admin</c>/<c>Basic</c> roles, the root tenant's <c>Admin</c> additionally
/// granted the root permission set, the <c>All Users</c>/<c>Administrators</c> system groups and a
/// bootstrap <c>&lt;TENANTID&gt;.ADMIN</c> user. This is exactly what Identity hard-coded before
/// <see cref="IIdentitySeedPolicy"/> existed, so a host that registers it behaves identically.
/// Registered by the SaaS composition root (<c>FSH.Starter.Api</c> / <c>FSH.Starter.DbMigrator</c>).
/// </summary>
public sealed class SaasIdentitySeedPolicy : IIdentitySeedPolicy
{
    private const string AllUsersGroupName = "All Users";
    private const string AdministratorsGroupName = "Administrators";

    public IReadOnlyList<IdentitySeedRole> Roles { get; } =
    [
        new(RoleConstants.Admin,
        [
            new IdentitySeedPermissionGrant(IdentitySeedPermissionView.Admin),
            new IdentitySeedPermissionGrant(IdentitySeedPermissionView.Root, RootTenantOnly: true)
        ]),
        new(RoleConstants.Basic, [new IdentitySeedPermissionGrant(IdentitySeedPermissionView.Basic)])
    ];

    public string SuperRoleName => RoleConstants.Admin;

    public IReadOnlyList<IdentitySeedGroup> Groups { get; } =
    [
        new(
            AllUsersGroupName,
            "Default group for all users. New users are automatically added to this group.",
            IsDefault: true,
            IsSystemGroup: true,
            RoleName: null),
        new(
            AdministratorsGroupName,
            "System group for administrators with full administrative privileges.",
            IsDefault: false,
            IsSystemGroup: true,
            RoleName: RoleConstants.Admin)
    ];

    public IdentitySeedAdministrator? Administrator { get; } = new("{0}.{1}");
}
