using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Context;
using FSH.Framework.Persistence.Inteceptors;
using FSH.Framework.Shared.Multitenancy;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Files.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Files.Tests.Support;

/// <summary>
/// Real FilesDbContext over EF InMemory. Contexts from one harness share a database while Finbuckle's
/// tenant is installed before construction, matching the production tenant-filter lifecycle.
/// </summary>
internal sealed class FilesTestHarness
{
    public const string TenantA = "tenant-alpha";
    public const string TenantB = "tenant-beta";

    private readonly TestTenantAccessor _tenantAccessor = new();

    public string DatabaseName { get; } = $"files-{Guid.NewGuid():N}";
    public IMultiTenantContextAccessor<AppTenantInfo> TenantAccessor => _tenantAccessor;

    public FilesDbContext CreateContext(
        string? tenantId = TenantA,
        bool withAuditInterceptor = false,
        ICurrentUser? currentUser = null)
    {
        ((IMultiTenantContextSetter)_tenantAccessor).MultiTenantContext =
            new MultiTenantContext<AppTenantInfo>(
                new AppTenantInfo(tenantId ?? string.Empty, tenantId ?? string.Empty));

        var builder = new DbContextOptionsBuilder<FilesDbContext>()
            .UseInMemoryDatabase(DatabaseName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning));
        if (withAuditInterceptor)
        {
            builder.AddInterceptors(new AuditableEntitySaveChangesInterceptor(
                currentUser ?? Substitute.For<ICurrentUser>(),
                TimeProvider.System));
        }

        var settings = Options.Create(new DatabaseOptions());
        var environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns("Development");
        return new FilesDbContext(_tenantAccessor, builder.Options, settings, environment);
    }

    public void AddFilesServices(IServiceCollection services, string? tenantId = TenantA)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IMultiTenantContextAccessor<AppTenantInfo>>(_tenantAccessor);
        services.AddSingleton<IMultiTenantContextSetter>(_tenantAccessor);
        services.AddScoped(_ => CreateContext(tenantId));
    }

    private sealed class TestTenantAccessor : IMultiTenantContextAccessor<AppTenantInfo>, IMultiTenantContextSetter
    {
        public IMultiTenantContext<AppTenantInfo> MultiTenantContext { get; set; } =
            new MultiTenantContext<AppTenantInfo>(new AppTenantInfo());

        IMultiTenantContext IMultiTenantContextAccessor.MultiTenantContext => MultiTenantContext;

        // Finbuckle splits the ambient context getter and setter across two interfaces.
#pragma warning disable S2376
        IMultiTenantContext IMultiTenantContextSetter.MultiTenantContext
        {
            set => MultiTenantContext = (IMultiTenantContext<AppTenantInfo>)value;
        }
#pragma warning restore S2376
    }
}
