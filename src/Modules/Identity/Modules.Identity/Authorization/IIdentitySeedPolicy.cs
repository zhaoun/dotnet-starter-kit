using FSH.Framework.Shared.Constants;
using System.Globalization;

namespace FSH.Modules.Identity.Authorization;

/// <summary>
/// The seed shape Identity writes into a tenant: which built-in roles exist, what each of them is
/// granted, which system groups are created and whether a bootstrap administrator user is minted.
///
/// Identity itself deliberately has no opinion about this. The shape is a distribution question, not
/// a module question, so the composition root that loads Identity must register exactly one
/// implementation — <see cref="SaasIdentitySeedPolicy"/> for the SaaS edition
/// (<c>Admin</c>/<c>Basic</c>) or <see cref="PrivateIdentitySeedPolicy"/> for the on-prem/private
/// edition (<c>Owner</c>/<c>User</c>). Nothing in core registers a default and there is no runtime
/// edition switch: a binary that never names a policy fails at startup
/// (<see cref="IdentitySeedPolicyStartupValidator"/>), which is the point.
///
/// Both <c>IdentityDbInitializer</c> (first seed) and <see cref="RolePermissionSyncer"/>
/// (startup reconciliation) read this contract, so a role's permissions cannot be seeded one way and
/// synced another.
/// </summary>
public interface IIdentitySeedPolicy
{
    /// <summary>
    /// The built-in roles the seeder creates, in seed order. The startup sync walks the same list,
    /// super role last.
    /// </summary>
    IReadOnlyList<IdentitySeedRole> Roles { get; }

    /// <summary>
    /// The role carrying the broad permission set — <see cref="RoleConstants.Admin"/> for SaaS,
    /// <see cref="RoleConstants.Owner"/> for the private edition. The bootstrap administrator is put
    /// in this role, the system administrator group is bound to it, and the startup sync reconciles
    /// it last.
    /// </summary>
    string SuperRoleName { get; }

    /// <summary>The system groups the seeder creates, in seed order.</summary>
    IReadOnlyList<IdentitySeedGroup> Groups { get; }

    /// <summary>
    /// The bootstrap administrator user the seeder mints per tenant, or <see langword="null"/> when
    /// the edition seeds none.
    /// </summary>
    IdentitySeedAdministrator? Administrator { get; }
}

/// <summary>
/// One built-in role: its name and the permission grants it receives.
/// </summary>
/// <param name="Name">The role name as stored in the tenant's <c>Roles</c> table.</param>
/// <param name="Grants">
/// The permission batches for this role, in the order the seeder writes them. Kept as batches rather
/// than a flattened list because a root tenant's super role is granted its base set and its root set
/// in two separate writes, and that interleaving (including the per-batch duplicate-grant handling)
/// is what the SaaS host has always done.
/// </param>
public sealed record IdentitySeedRole(string Name, IReadOnlyList<IdentitySeedPermissionGrant> Grants)
{
    /// <summary>
    /// The full target permission set for this role in the given tenant, in grant order and
    /// de-duplicated by value. This is what <see cref="RolePermissionSyncer"/> reconciles the role's
    /// claims against.
    /// </summary>
    public IReadOnlyList<FshPermission> ResolvePermissions(bool isRootTenant)
    {
        ArgumentNullException.ThrowIfNull(Grants);

        return [.. Grants
            .Select(grant => grant.Resolve(isRootTenant))
            .SelectMany(permissions => permissions)
            .Distinct()];
    }
}

/// <summary>
/// Which view of the permission catalog a grant projects. The views are the live
/// <see cref="PermissionConstants"/> projections, so a grant follows whatever the loaded modules
/// registered — a policy never lists permission names itself.
/// </summary>
public enum IdentitySeedPermissionView
{
    /// <summary>Every permission flagged basic.</summary>
    Basic = 0,

    /// <summary>Every non-root permission.</summary>
    Admin = 1,

    /// <summary>Every root (vendor-operator) permission. Only ever meaningful in the root tenant.</summary>
    Root = 2,
}

/// <summary>
/// One permission batch granted to a built-in role.
/// </summary>
/// <param name="View">The catalog view to project.</param>
/// <param name="RootTenantOnly">
/// When <see langword="true"/> the batch applies only while the current Finbuckle tenant is
/// <c>root</c>. This is the single place the "the root tenant's super role also gets the root
/// permissions" rule is expressed, so an edition that has no root tenant can never reach it.
/// </param>
public sealed record IdentitySeedPermissionGrant(IdentitySeedPermissionView View, bool RootTenantOnly = false)
{
    /// <summary>The catalog view this grant projects, or an empty batch when it does not apply.</summary>
    public IReadOnlyList<FshPermission> Resolve(bool isRootTenant)
    {
        if (RootTenantOnly && !isRootTenant)
        {
            return [];
        }

        return View switch
        {
            IdentitySeedPermissionView.Basic => PermissionConstants.Basic,
            IdentitySeedPermissionView.Admin => PermissionConstants.Admin,
            IdentitySeedPermissionView.Root => PermissionConstants.Root,
            _ => []
        };
    }
}

/// <summary>
/// A system group the seeder creates.
/// </summary>
/// <param name="Name">Group name, matched on re-seed together with <paramref name="IsSystemGroup"/>.</param>
/// <param name="Description">Free-text description stored on the group.</param>
/// <param name="IsDefault">When <see langword="true"/>, new users land in this group automatically.</param>
/// <param name="IsSystemGroup">When <see langword="true"/>, the group is operator-locked.</param>
/// <param name="RoleName">
/// The built-in role to bind to the group, or <see langword="null"/> to bind none. Bindings are
/// idempotent, so re-running the seeder never duplicates the row.
/// </param>
public sealed record IdentitySeedGroup(
    string Name,
    string? Description,
    bool IsDefault,
    bool IsSystemGroup,
    string? RoleName);

/// <summary>
/// The bootstrap administrator user the seeder mints for a tenant. The e-mail always comes from
/// <c>TenantInfo.AdminEmail</c> and the initial password from the existing two-source lookup
/// (buffered CreateTenant password, then <c>Seed:DefaultAdminPassword</c>); only the user name is
/// edition-specific.
/// </summary>
/// <param name="UserNameFormat">
/// A composite format whose <c>{0}</c> is the trimmed tenant id and whose <c>{1}</c> is
/// <see cref="IIdentitySeedPolicy.SuperRoleName"/>. The result is stored upper-cased, as the SaaS
/// host has always stored <c>&lt;TENANTID&gt;.ADMIN</c>.
/// </param>
public sealed record IdentitySeedAdministrator(string UserNameFormat)
{
    /// <summary>The user name for the administrator of <paramref name="tenantId"/>.</summary>
    public string GetUserName(string tenantId, string superRoleName)
    {
        ArgumentNullException.ThrowIfNull(tenantId);
        ArgumentNullException.ThrowIfNull(superRoleName);

        return string
            .Format(CultureInfo.InvariantCulture, UserNameFormat, tenantId.Trim(), superRoleName)
            .ToUpperInvariant();
    }
}
