using FSH.Framework.Shared.Constants;
using FSH.Modules.Identity.Authorization;

namespace Identity.Tests.Authorization;

/// <summary>Forces sequential execution — these tests seed the process-global
/// <see cref="PermissionConstants"/> registry, which siblings running in parallel would otherwise
/// read half-populated. The "Collection" suffix is xUnit's required convention for collection
/// definitions.</summary>
[CollectionDefinition("IdentitySeedPolicy", DisableParallelization = true)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "xUnit convention.")]
public sealed class IdentitySeedPolicyCollection;

/// <summary>
/// Contract tests for the two <see cref="IIdentitySeedPolicy"/> implementations: the role set, the
/// permission projection of every role (including the root-tenant rule that only SaaS's super role
/// can ever collect), the system group definitions and the bootstrap administrator's name.
///
/// <c>IdentityDbInitializer</c> and <c>RolePermissionSyncer</c> both read these projections, so what
/// is asserted here is what gets seeded and what gets reconciled. No database involved — the policies
/// are pure data.
/// </summary>
[Collection("IdentitySeedPolicy")]
public sealed class IdentitySeedPolicyTests
{
    // Three catalog fixtures that exercise each view exactly once: basic (⊂ admin), admin-only, root-only.
    private static readonly FshPermission BasicPermission = new("Fixture Basic View", "View", "SeedFixtureBasic", IsBasic: true);
    private static readonly FshPermission AdminPermission = new("Fixture Admin Update", "Update", "SeedFixtureAdmin");
    private static readonly FshPermission RootPermission = new("Fixture Root Create", "Create", "SeedFixtureRoot", IsRoot: true);

    private static readonly IReadOnlyList<string> AdminViewNames = [BasicPermission.Name, AdminPermission.Name];
    private static readonly IReadOnlyList<string> BasicViewNames = [BasicPermission.Name];
    private static readonly IReadOnlyList<string> RootViewNames = [RootPermission.Name];

    private readonly SaasIdentitySeedPolicy _saas = new();
    private readonly PrivateIdentitySeedPolicy _private = new();

    public IdentitySeedPolicyTests()
    {
        // PermissionConstants is the live registry Identity reads. Register() dedupes by name, so
        // re-adding the fixture for each test instance is a no-op after the first.
        PermissionConstants.Register([BasicPermission, AdminPermission, RootPermission]);
    }

    #region SaaS — roles

    [Fact]
    public void SaasPolicy_Should_SeedAdminThenBasicRoles_When_RolesAreRequested()
    {
        _saas.Roles.Select(role => role.Name).ShouldBe(["Admin", "Basic"]);
        _saas.SuperRoleName.ShouldBe(RoleConstants.Admin);
    }

    [Fact]
    public void SaasPolicy_Should_GrantAdminAndRootPermissionsToAdmin_When_RootTenant()
    {
        IdentitySeedRole admin = RoleOf(_saas, RoleConstants.Admin);

        admin.ResolvePermissions(isRootTenant: true).Select(p => p.Name)
            .ShouldBe([.. AdminViewNames, .. RootViewNames]);
    }

    [Fact]
    public void SaasPolicy_Should_NotGrantRootPermissionsToAdmin_When_NotRootTenant()
    {
        IdentitySeedRole admin = RoleOf(_saas, RoleConstants.Admin);

        IReadOnlyList<string> granted = admin.ResolvePermissions(isRootTenant: false).Select(p => p.Name).ToList();

        granted.ShouldBe(AdminViewNames);
        granted.Contains(RootPermission.Name).ShouldBeFalse();
    }

    [Fact]
    public void SaasPolicy_Should_WriteAdminBaseAndRootAsSeparateGrantBatches_When_RootTenant()
    {
        // The seeder saves per batch — the root batch being its own write is what keeps the
        // duplicate-claim race handling scoped to the batch that actually collided.
        IdentitySeedRole admin = RoleOf(_saas, RoleConstants.Admin);

        admin.Grants.Count.ShouldBe(2);
        admin.Grants[0].View.ShouldBe(IdentitySeedPermissionView.Admin);
        admin.Grants[0].RootTenantOnly.ShouldBeFalse();
        admin.Grants[0].Resolve(isRootTenant: false).Select(p => p.Name).ShouldBe(AdminViewNames);

        admin.Grants[1].View.ShouldBe(IdentitySeedPermissionView.Root);
        admin.Grants[1].RootTenantOnly.ShouldBeTrue();
        admin.Grants[1].Resolve(isRootTenant: false).ShouldBeEmpty();
        admin.Grants[1].Resolve(isRootTenant: true).Select(p => p.Name).ShouldBe(RootViewNames);
    }

    [Fact]
    public void SaasPolicy_Should_GrantOnlyBasicPermissionsToBasic_When_AnyTenant()
    {
        IdentitySeedRole basic = RoleOf(_saas, RoleConstants.Basic);

        basic.ResolvePermissions(isRootTenant: true).Select(p => p.Name).ShouldBe(BasicViewNames);
        basic.ResolvePermissions(isRootTenant: false).Select(p => p.Name).ShouldBe(BasicViewNames);
    }

    #endregion

    #region SaaS — groups and bootstrap user

    [Fact]
    public void SaasPolicy_Should_DefineAllUsersAndAdministratorsSystemGroups_When_GroupsAreRequested()
    {
        _saas.Groups.Count.ShouldBe(2);

        IdentitySeedGroup allUsers = _saas.Groups[0];
        allUsers.Name.ShouldBe("All Users");
        allUsers.Description.ShouldBe("Default group for all users. New users are automatically added to this group.");
        allUsers.IsDefault.ShouldBeTrue();
        allUsers.IsSystemGroup.ShouldBeTrue();
        allUsers.RoleName.ShouldBeNull();

        IdentitySeedGroup administrators = _saas.Groups[1];
        administrators.Name.ShouldBe("Administrators");
        administrators.Description.ShouldBe("System group for administrators with full administrative privileges.");
        administrators.IsDefault.ShouldBeFalse();
        administrators.IsSystemGroup.ShouldBeTrue();
        administrators.RoleName.ShouldBe(RoleConstants.Admin);
    }

    [Fact]
    public void SaasPolicy_Should_MintTenantIdDotAdminBootstrapUser_When_UserNameIsBuilt()
    {
        IdentitySeedAdministrator? administrator = _saas.Administrator;

        administrator.ShouldNotBeNull();
        administrator.GetUserName("acme", _saas.SuperRoleName).ShouldBe("ACME.ADMIN");
        administrator.GetUserName(" Acme ", _saas.SuperRoleName).ShouldBe("ACME.ADMIN");
    }

    #endregion

    #region Private — roles

    [Fact]
    public void PrivatePolicy_Should_SeedOwnerThenUserRoles_When_RolesAreRequested()
    {
        _private.Roles.Select(role => role.Name).ShouldBe(["Owner", "User"]);
        _private.SuperRoleName.ShouldBe(RoleConstants.Owner);
    }

    [Fact]
    public void PrivatePolicy_Should_NeverGrantRootPermissionsToOwner_When_RootTenant()
    {
        IdentitySeedRole owner = RoleOf(_private, RoleConstants.Owner);

        IReadOnlyList<string> granted = owner.ResolvePermissions(isRootTenant: true).Select(p => p.Name).ToList();

        granted.ShouldBe(AdminViewNames);
        granted.Contains(RootPermission.Name).ShouldBeFalse();
    }

    [Fact]
    public void PrivatePolicy_Should_GrantAdminPermissionsToOwner_When_NotRootTenant()
    {
        IdentitySeedRole owner = RoleOf(_private, RoleConstants.Owner);

        owner.ResolvePermissions(isRootTenant: false).Select(p => p.Name).ShouldBe(AdminViewNames);
        owner.Grants.Count.ShouldBe(1);
        owner.Grants[0].View.ShouldBe(IdentitySeedPermissionView.Admin);
    }

    [Fact]
    public void PrivatePolicy_Should_GrantOnlyBasicPermissionsToUser_When_AnyTenant()
    {
        IdentitySeedRole user = RoleOf(_private, RoleConstants.User);

        user.ResolvePermissions(isRootTenant: true).Select(p => p.Name).ShouldBe(BasicViewNames);
        user.ResolvePermissions(isRootTenant: false).Select(p => p.Name).ShouldBe(BasicViewNames);
    }

    #endregion

    #region Private — groups and bootstrap user

    [Fact]
    public void PrivatePolicy_Should_DefineAllUsersAndAdministratorsSystemGroups_When_GroupsAreRequested()
    {
        _private.Groups.Count.ShouldBe(2);

        IdentitySeedGroup allUsers = _private.Groups[0];
        allUsers.Name.ShouldBe("All Users");
        allUsers.IsDefault.ShouldBeTrue();
        allUsers.IsSystemGroup.ShouldBeTrue();
        allUsers.RoleName.ShouldBeNull();

        IdentitySeedGroup administrators = _private.Groups[1];
        administrators.Name.ShouldBe("Administrators");
        administrators.IsDefault.ShouldBeFalse();
        administrators.IsSystemGroup.ShouldBeTrue();
        administrators.RoleName.ShouldBe(RoleConstants.Owner);
    }

    [Fact]
    public void PrivatePolicy_Should_MintOwnerDotTenantIdBootstrapUser_When_UserNameIsBuilt()
    {
        IdentitySeedAdministrator? administrator = _private.Administrator;

        administrator.ShouldNotBeNull();
        administrator.GetUserName("acme", _private.SuperRoleName).ShouldBe("OWNER.ACME");
    }

    #endregion

    #region Edge Cases

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothPolicies_Should_ContainEveryOrdinaryRoleProjectionInsideTheSuperRole_When_TenantIsRootOrNot(bool isRootTenant)
    {
        foreach (IIdentitySeedPolicy policy in new IIdentitySeedPolicy[] { _saas, _private })
        {
            IReadOnlyList<string> super = RoleOf(policy, policy.SuperRoleName)
                .ResolvePermissions(isRootTenant)
                .Select(p => p.Name)
                .ToList();
            IReadOnlyList<string> ordinary = policy.Roles
                .Where(role => role.Name != policy.SuperRoleName)
                .SelectMany(role => role.ResolvePermissions(isRootTenant))
                .Select(p => p.Name)
                .ToList();

            super.ShouldNotBeEmpty();
            ordinary.All(name => super.Contains(name)).ShouldBeTrue(
                $"{policy.GetType().Name}: an ordinary role must not hold a permission its super role lacks.");
        }
    }

    [Fact]
    public void SaasPolicy_Should_ReconcileOrdinaryRoleBeforeSuperRole_When_UsedByTheSyncer()
    {
        // RolePermissionSyncer walks Roles with the super role last — the order it reconciled before the
        // policy existed (Basic, then Admin). Locked here because the write order is observable in logs.
        IEnumerable<string> syncOrder = _saas.Roles
            .OrderBy(role => role.Name == _saas.SuperRoleName ? 1 : 0)
            .Select(role => role.Name);

        syncOrder.ShouldBe(["Basic", "Admin"]);
    }

    [Fact]
    public void RootOnlyGrant_Should_ResolveToNothing_When_TenantIsNotRoot()
    {
        var grant = new IdentitySeedPermissionGrant(IdentitySeedPermissionView.Root, RootTenantOnly: true);

        grant.Resolve(isRootTenant: false).ShouldBeEmpty();
        grant.Resolve(isRootTenant: true).Select(p => p.Name).ShouldBe(RootViewNames);
    }

    #endregion

    private static IdentitySeedRole RoleOf(IIdentitySeedPolicy policy, string roleName) =>
        policy.Roles.Single(role => string.Equals(role.Name, roleName, StringComparison.Ordinal));
}
