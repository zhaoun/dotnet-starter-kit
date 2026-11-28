using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Persistence.Context;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Data;

public sealed class AiDbContext : BaseDbContext
{
    public const string Schema = "ai";

    public AiDbContext(
        IMultiTenantContextAccessor<AppTenantInfo> multiTenantContextAccessor,
        DbContextOptions<AiDbContext> options,
        IOptions<DatabaseOptions> settings,
        IHostEnvironment environment) : base(multiTenantContextAccessor, options, settings, environment) { }

    public DbSet<AiConversation> AiConversations => Set<AiConversation>();
    public DbSet<AiMessage> AiMessages => Set<AiMessage>();
    public DbSet<AiTokenUsage> AiTokenUsages => Set<AiTokenUsage>();
    public DbSet<AiTenantModelSettings> AiTenantModelSettings => Set<AiTenantModelSettings>();
    public DbSet<AiUserModelAccess> AiUserModelAccess => Set<AiUserModelAccess>();
    public DbSet<AiSandboxLease> AiSandboxLeases => Set<AiSandboxLease>();
    public DbSet<AiSandboxInvocation> AiSandboxInvocations => Set<AiSandboxInvocation>();
    public DbSet<AiExtensionState> AiExtensionStates => Set<AiExtensionState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AiDbContext).Assembly);
        // base.OnModelCreating runs LAST so BaseDbContext's auto-apply sees
        // fully-configured entities (including HasMany child types).
        base.OnModelCreating(modelBuilder);
    }
}
