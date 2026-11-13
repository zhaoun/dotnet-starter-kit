using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Context;
using FSH.Framework.Persistence.Inteceptors;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Support;

/// <summary>
/// Builds a real <see cref="AiDbContext"/> over the EF InMemory provider, so handlers are exercised
/// against the actual model — query filters, tenant isolation and soft-delete conversion included —
/// without a database, Docker or network.
///
/// <para>
/// Every context created from one harness shares one in-memory database, so a test can write through
/// one context and read back through another.
/// </para>
///
/// <para>
/// The tenant is an argument to <see cref="CreateContext"/>, not a separate call, because Finbuckle's
/// <c>MultiTenantDbContext</c> captures the tenant id <b>in its constructor</b>: installing a different
/// ambient tenant afterwards does not re-filter a context that already exists. To read the same rows as
/// another tenant, create a second context — it lands on the same database.
/// </para>
/// </summary>
internal sealed class AiTestHarness
{
    public const string TenantA = "tenant-alpha";
    public const string TenantB = "tenant-beta";

    private readonly TestTenantAccessor _tenantAccessor = new();

    /// <summary>Shared by every context this harness creates.</summary>
    public string DatabaseName { get; } = $"ai-{Guid.NewGuid():N}";

    /// <summary>
    /// Creates a context bound to <paramref name="tenantId"/>. Pass null for an anonymous/no-tenant context.
    /// </summary>
    /// <param name="tenantId">Tenant to install as ambient before the context is constructed.</param>
    /// <param name="withAuditInterceptor">
    /// Attaches the production soft-delete/audit interceptor. A hand-built context does not get it from
    /// DI, so any test asserting that a <c>Remove</c> becomes an <c>IsDeleted</c> flip needs this.
    /// </param>
    /// <param name="currentUser">Substitute the interceptor stamps <c>DeletedBy</c>/<c>CreatedBy</c> from.</param>
    public AiDbContext CreateContext(
        string? tenantId = TenantA,
        bool withAuditInterceptor = false,
        ICurrentUser? currentUser = null)
    {
        ((IMultiTenantContextSetter)_tenantAccessor).MultiTenantContext =
            new MultiTenantContext<AppTenantInfo>(
                new AppTenantInfo(tenantId ?? string.Empty, tenantId ?? string.Empty));

        var builder = new DbContextOptionsBuilder<AiDbContext>()
            .UseInMemoryDatabase(DatabaseName);

        if (withAuditInterceptor)
        {
            builder.AddInterceptors(new AuditableEntitySaveChangesInterceptor(
                currentUser ?? Substitute.For<ICurrentUser>(),
                TimeProvider.System));
        }

        var settings = Options.Create(new DatabaseOptions());
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns("Development");

        return new AiDbContext(_tenantAccessor, builder.Options, settings, environment);
    }

    /// <summary>
    /// Builds a container for services that resolve <see cref="AiDbContext"/> through DI and install
    /// the ambient tenant themselves (the agent session store does exactly that). Contexts still land
    /// on this harness's shared in-memory database.
    /// </summary>
    public ServiceProvider CreateProvider(string? tenantId = TenantA)
    {
        var services = new ServiceCollection();
        AddAiServices(services, tenantId);
        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Registers the tenant accessor and a scoped <see cref="AiDbContext"/> on any container, so a
    /// probe can compose the module's real services on top of the same in-memory database.
    /// </summary>
    public void AddAiServices(IServiceCollection services, string? tenantId = TenantA)
    {
        ArgumentNullException.ThrowIfNull(services);

        var accessor = new TestTenantAccessor();
        ((IMultiTenantContextSetter)accessor).MultiTenantContext =
            new MultiTenantContext<AppTenantInfo>(
                new AppTenantInfo(tenantId ?? string.Empty, tenantId ?? string.Empty));

        services.AddSingleton<IMultiTenantContextAccessor<AppTenantInfo>>(accessor);
        services.AddSingleton<IMultiTenantContextSetter>(accessor);
        services.AddScoped(_ => CreateContext(tenantId));
    }

    private sealed class TestTenantAccessor : IMultiTenantContextAccessor<AppTenantInfo>, IMultiTenantContextSetter
    {
        private IMultiTenantContext<AppTenantInfo> _context = new MultiTenantContext<AppTenantInfo>(new AppTenantInfo());

        public IMultiTenantContext<AppTenantInfo> MultiTenantContext => _context;

        IMultiTenantContext IMultiTenantContextAccessor.MultiTenantContext => _context;

        IMultiTenantContext IMultiTenantContextSetter.MultiTenantContext
        {
            set => _context = (IMultiTenantContext<AppTenantInfo>)value;
        }
    }
}
