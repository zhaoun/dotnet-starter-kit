using FSH.Framework.Shared.Constants;

namespace FSH.Modules.Identity.Authorization;

/// <summary>
/// The private/on-prem seed shape: <c>Owner</c>/<c>User</c> roles, <c>Owner</c> capped at the
/// non-root catalog, the <c>All Users</c>/<c>Administrators</c> system groups and a bootstrap
/// <c>OWNER.&lt;TENANTID&gt;</c> user. Registered by the private composition root.
///
/// The deliberate difference from SaaS is the absence of any <see cref="IdentitySeedPermissionView.Root"/>
/// grant: a single-tenant installation has no vendor tenant, so nothing may ever collect the
/// cross-tenant permission set — and no comparison against the <c>root</c> tenant id can
/// grant it by accident. The root-tenant branches that remain in core Identity (self-registration,
/// admin e-mail confirmation, tenant session listing, the login expiry check) are inert here for the
/// same reason: without a <c>root</c> tenant row no caller can ever satisfy them, so they need no
/// edition switch.
/// </summary>
public sealed class PrivateIdentitySeedPolicy : IIdentitySeedPolicy
{
    private const string AllUsersGroupName = "All Users";
    private const string AdministratorsGroupName = "Administrators";

    public IReadOnlyList<IdentitySeedRole> Roles { get; } =
    [
        new(RoleConstants.Owner, [new IdentitySeedPermissionGrant(IdentitySeedPermissionView.Admin)]),
        new(RoleConstants.User, [new IdentitySeedPermissionGrant(IdentitySeedPermissionView.Basic)])
    ];

    public string SuperRoleName => RoleConstants.Owner;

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
            RoleName: RoleConstants.Owner)
    ];

    public IdentitySeedAdministrator? Administrator { get; } = new("Owner.{0}");
}
