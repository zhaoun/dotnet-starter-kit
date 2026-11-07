using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Persistence;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Identity.Authorization;
using FSH.Modules.Identity.Domain;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Identity.Data;

internal sealed class IdentityDbInitializer(
    ILogger<IdentityDbInitializer> logger,
    IdentityDbContext context,
    RoleManager<FshRole> roleManager,
    UserManager<FshUser> userManager,
    TimeProvider timeProvider,
    IMultiTenantContextAccessor<AppTenantInfo> multiTenantContextAccessor,
    IIdentitySeedPolicy seedPolicy,
    ITenantInitialPasswordBuffer passwordBuffer,
    IConfiguration configuration) : IDbInitializer
{
    public async Task MigrateAsync(CancellationToken cancellationToken)
    {
        if ((await context.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).Any())
        {
            await context.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("[{Tenant}] applied database migrations for identity module", context.TenantInfo?.Identifier);
            }
        }
    }

    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        await SeedRolesAsync(cancellationToken);
        await SeedSystemGroupsAsync(cancellationToken);
        await SeedAdminUserAsync(cancellationToken);
    }

    private async Task SeedRolesAsync(CancellationToken cancellationToken = default)
    {
        bool isRootTenant = multiTenantContextAccessor.MultiTenantContext.TenantInfo?.Id == MultitenancyConstants.Root.Id;

        foreach (IdentitySeedRole seedRole in seedPolicy.Roles)
        {
            string roleName = seedRole.Name;
            if (await roleManager.Roles.SingleOrDefaultAsync(r => r.Name == roleName, cancellationToken)
                is not FshRole role)
            {
                // create role
                role = new FshRole(roleName, $"{roleName} Role for {multiTenantContextAccessor.MultiTenantContext.TenantInfo?.Id} Tenant");
                await roleManager.CreateAsync(role);
            }

            // Assign permissions — one write per grant batch, in the order the policy lists them, so
            // a root-only batch stays a separate save from the base batch exactly as before.
            foreach (IdentitySeedPermissionGrant grant in seedRole.Grants)
            {
                await AssignPermissionsToRoleAsync(context, grant.Resolve(isRootTenant), role, cancellationToken);
            }
        }
    }

    private async Task AssignPermissionsToRoleAsync(IdentityDbContext dbContext, IReadOnlyList<FshPermission> permissions, FshRole role, CancellationToken cancellationToken = default)
    {
        var currentClaims = await roleManager.GetClaimsAsync(role);
        var newClaims = permissions
            .Where(permission => !currentClaims.Any(c => c.Type == ClaimConstants.Permission && c.Value == permission.Name))
            .Select(permission => new FshRoleClaim
            {
                RoleId = role.Id,
                ClaimType = ClaimConstants.Permission,
                ClaimValue = permission.Name,
                CreatedBy = "application",
                CreatedOn = timeProvider.GetUtcNow()
            })
            .ToList();

        foreach (var claim in newClaims)
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("Seeding {Role} Permission '{Permission}' for '{TenantId}' Tenant.", role.Name, claim.ClaimValue, multiTenantContextAccessor.MultiTenantContext.TenantInfo?.Id);
            }
            await dbContext.RoleClaims.AddAsync(claim, cancellationToken);
        }

        if (newClaims.Count == 0)
        {
            return;
        }

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }
        catch (DbUpdateException ex) when (RoleClaimUniqueness.IsDuplicateRoleClaim(ex))
        {
            // Another writer (the startup permission sync or a second instance) inserted the same grant
            // first, so the role already holds it. Drop the rejected entries so later saves don't retry them.
            dbContext.ChangeTracker.Clear();
        }

        logger.LogRoleClaimsAlreadyInserted(role.Name, multiTenantContextAccessor.MultiTenantContext.TenantInfo?.Id);
    }

    private async Task SeedSystemGroupsAsync(CancellationToken cancellationToken = default)
    {
        var tenantId = multiTenantContextAccessor.MultiTenantContext.TenantInfo?.Id;
        if (string.IsNullOrWhiteSpace(tenantId))
        {
            return;
        }

        // Seed the policy's system groups. "All Users" is the default group every new user lands in;
        // "Administrators" is operator-locked and bound to a built-in role below.
        var seededGroups = new List<(IdentitySeedGroup Definition, Group Group)>();
        foreach (IdentitySeedGroup definition in seedPolicy.Groups)
        {
            var group = await context.Groups
                .AsNoTracking()
                .FirstOrDefaultAsync(g => g.Name == definition.Name && g.IsSystemGroup, cancellationToken);

            if (group is null)
            {
                group = Group.Create(
                    name: definition.Name,
                    description: definition.Description,
                    isDefault: definition.IsDefault,
                    isSystemGroup: definition.IsSystemGroup,
                    createdBy: "System");

                await context.Groups.AddAsync(group, cancellationToken);
                if (logger.IsEnabled(LogLevel.Information))
                {
                    logger.LogInformation("Seeding '{GroupName}' system group for '{TenantId}' Tenant.", definition.Name, tenantId);
                }
            }

            seededGroups.Add((definition, group));
        }

        await context.SaveChangesAsync(cancellationToken);

        // Bind each group that declares a role (the Administrators group → the super role).
        foreach ((IdentitySeedGroup definition, Group group) in seededGroups)
        {
            if (definition.RoleName is string boundRoleName)
            {
                var boundRole = await roleManager.FindByNameAsync(boundRoleName);
                if (boundRole is not null)
                {
                    var existingGroupRole = await context.GroupRoles
                        .AsNoTracking()
                        .FirstOrDefaultAsync(gr => gr.GroupId == group.Id && gr.RoleId == boundRole.Id, cancellationToken);

                    if (existingGroupRole is null)
                    {
                        context.GroupRoles.Add(GroupRole.Create(group.Id, boundRole.Id));

                        await context.SaveChangesAsync(cancellationToken);
                        if (logger.IsEnabled(LogLevel.Information))
                        {
                            logger.LogInformation("Assigned Admin role to '{GroupName}' group for '{TenantId}' Tenant.", definition.Name, tenantId);
                        }
                    }
                }
            }
        }
    }

    private async Task SeedAdminUserAsync(CancellationToken cancellationToken = default)
    {
        // A policy without a bootstrap administrator seeds no user at all — the operator provisions
        // accounts through the tenant's own flow.
        if (seedPolicy.Administrator is not IdentitySeedAdministrator administrator)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(multiTenantContextAccessor.MultiTenantContext.TenantInfo?.Id) || string.IsNullOrWhiteSpace(multiTenantContextAccessor.MultiTenantContext.TenantInfo?.AdminEmail))
        {
            return;
        }

        if (await userManager.Users.FirstOrDefaultAsync(u => u.Email == multiTenantContextAccessor.MultiTenantContext.TenantInfo.AdminEmail, cancellationToken)
            is not FshUser adminUser)
        {
            string adminUserName = administrator.GetUserName(
                multiTenantContextAccessor.MultiTenantContext.TenantInfo.Id,
                seedPolicy.SuperRoleName);
            adminUser = new FshUser
            {
                FirstName = multiTenantContextAccessor.MultiTenantContext.TenantInfo?.Id.Trim().ToUpperInvariant(),
                LastName = seedPolicy.SuperRoleName,
                Email = multiTenantContextAccessor.MultiTenantContext.TenantInfo?.AdminEmail,
                UserName = adminUserName,
                EmailConfirmed = true,
                PhoneNumberConfirmed = true,
                NormalizedEmail = multiTenantContextAccessor.MultiTenantContext.TenantInfo?.AdminEmail.ToUpperInvariant(),
                NormalizedUserName = adminUserName.ToUpperInvariant(),
                // No default avatar: the asset was never shipped, and baking an absolute
                // {OriginUrl}/… URL at seed time pinned it to the seeder's localhost origin
                // (migrator has no OriginOptions). Leave null → the SPA renders initials.
                ImageUrl = null,
                IsActive = true
            };

            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("Seeding Default Admin User for '{TenantId}' Tenant.", multiTenantContextAccessor.MultiTenantContext.TenantInfo?.Id);
            }
            var initialPassword = ResolveInitialAdminPassword(multiTenantContextAccessor.MultiTenantContext.TenantInfo!.Id);
            var password = new PasswordHasher<FshUser>();
            adminUser.PasswordHash = password.HashPassword(adminUser, initialPassword);
            // MUST check IdentityResult: a silent failure (password-policy reject, transient DB error)
            // would mark provisioning "Completed" with no admin user; throwing makes it a retryable Failed.
            var createResult = await userManager.CreateAsync(adminUser);
            if (!createResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Failed to seed admin user for tenant '{multiTenantContextAccessor.MultiTenantContext.TenantInfo.Id}': "
                    + string.Join("; ", createResult.Errors.Select(e => e.Description)));
            }
        }

        // Assign role to user
        if (!await userManager.IsInRoleAsync(adminUser, seedPolicy.SuperRoleName))
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("Assigning Admin Role to Admin User for '{TenantId}' Tenant.", multiTenantContextAccessor.MultiTenantContext.TenantInfo?.Id);
            }
            await userManager.AddToRoleAsync(adminUser, seedPolicy.SuperRoleName);
        }
    }

    /// <summary>
    /// Resolve the initial password for the admin user being seeded into a tenant.
    /// Lookup order:
    ///   1. <see cref="ITenantInitialPasswordBuffer"/> — set by <c>CreateTenantCommandHandler</c>
    ///      for runtime-created tenants (atomic consume, gone after this call).
    ///   2. <c>Seed:DefaultAdminPassword</c> from configuration — covers the framework's
    ///      root-tenant seed at startup and any test-host bootstrap. Operators set this
    ///      via env var / user-secrets / production secrets manager.
    /// Throws if neither source supplies a password — refusing to seed is safer than
    /// minting an admin user with a predictable secret.
    /// </summary>
    private string ResolveInitialAdminPassword(string tenantId)
    {
        var buffered = passwordBuffer.TryConsume(tenantId);
        if (!string.IsNullOrWhiteSpace(buffered))
        {
            return buffered;
        }

        var fromConfig = configuration["Seed:DefaultAdminPassword"];
        if (!string.IsNullOrWhiteSpace(fromConfig))
        {
            return fromConfig;
        }

        throw new InvalidOperationException(
            $"No initial admin password available for tenant '{tenantId}'. " +
            "Supply AdminPassword on the CreateTenant request, or set " +
            "'Seed:DefaultAdminPassword' in configuration for the root/startup seed.");
    }
}