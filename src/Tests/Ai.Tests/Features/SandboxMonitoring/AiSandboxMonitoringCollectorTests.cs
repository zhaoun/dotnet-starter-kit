using Ai.Tests.Support;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services;
using FSH.Modules.Ai.Services.Sandboxes;
using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using FSH.Modules.Ai.Services.Sandboxes.Monitoring;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;

namespace Ai.Tests.Features.SandboxMonitoring;

public sealed class AiSandboxMonitoringCollectorTests
{
    private readonly AiTestHarness _harness = new();
    private readonly DateTime _now = new(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task CaptureAsync_Should_Reconcile_Provider_And_Local_Instances()
    {
        // Arrange
        FakeStore store = new();
        FakeInventory inventory = new(
        [
            new AiSandboxProviderInstance("matched", "base", "Running", _now.AddMinutes(-10), _now.AddMinutes(50)),
            new AiSandboxProviderInstance("vendor-only", "base", "Running", _now.AddMinutes(-5), _now.AddMinutes(55)),
        ]);
        Guid leaseId = await SeedLocalAsync("matched");
        await SeedLocalAsync("lease-only");
        AiSandboxMonitoringCollector collector = CreateCollector(store, inventory);

        // Act
        AiSandboxMonitoringSnapshot snapshot = await collector.CaptureAsync(CancellationToken.None);

        // Assert
        snapshot.Summary.ControlPlaneState.ShouldBe("Reachable");
        snapshot.Summary.Counts.Total.ShouldBe(3);
        snapshot.Summary.Counts.VendorOnly.ShouldBe(1);
        snapshot.Summary.Counts.LeaseOnly.ShouldBe(1);
        snapshot.Instances.Single(i => i.InstanceId == "matched").LeaseId.ShouldBe(leaseId);
        snapshot.Instances.Single(i => i.InstanceId == "matched").InvocationCount.ShouldBe(2);
        snapshot.Instances.Single(i => i.InstanceId == "matched").FailedCount.ShouldBe(1);
        snapshot.Instances.Single(i => i.InstanceId == "matched").P95DurationMs.ShouldBe(200);
        snapshot.Instances.Single(i => i.InstanceId == "vendor-only").ReconciliationStatus.ShouldBe("VendorOnly");
        snapshot.Instances.Single(i => i.InstanceId == "lease-only").ReconciliationStatus.ShouldBe("LeaseOnly");
        store.Snapshot.ShouldBe(snapshot);
    }

    [Fact]
    public async Task CaptureAsync_Should_Mark_Local_Instances_Unknown_When_Inventory_Fails()
    {
        // Arrange
        FakeStore store = new();
        FakeInventory inventory = new([]) { Failure = new InvalidOperationException("vendor down") };
        await SeedLocalAsync("local-only");
        AiSandboxMonitoringCollector collector = CreateCollector(store, inventory);

        // Act
        AiSandboxMonitoringSnapshot snapshot = await collector.CaptureAsync(CancellationToken.None);

        // Assert
        snapshot.Summary.ControlPlaneState.ShouldBe("Degraded");
        snapshot.Summary.InventorySupport.ShouldBe("Unknown");
        snapshot.Summary.PartialErrors.ShouldContain("inventory-unavailable");
        snapshot.Instances.ShouldHaveSingleItem().ReconciliationStatus.ShouldBe("Unknown");
        snapshot.Summary.Counts.LeaseOnly.ShouldBe(0);
    }

    [Fact]
    public async Task CaptureAsync_Should_Report_Unconfigured_Without_Contacting_Vendor()
    {
        // Arrange
        FakeStore store = new();
        FakeInventory inventory = new([]);
        AiSandboxMonitoringCollector collector = CreateCollector(store, inventory, configured: false);

        // Act
        AiSandboxMonitoringSnapshot snapshot = await collector.CaptureAsync(CancellationToken.None);

        // Assert
        snapshot.Summary.Configured.ShouldBeFalse();
        snapshot.Summary.ControlPlaneState.ShouldBe("Unconfigured");
        snapshot.Summary.ObservedAtUtc.ShouldBe(_now);
        inventory.Calls.ShouldBe(0);
        snapshot.Instances.ShouldBeEmpty();
    }

    private async Task<Guid> SeedLocalAsync(string sandboxId)
    {
        await using AiDbContext db = _harness.CreateContext();
        AiSandboxLeaseStore store = new(
            db,
            new FakeLifecycle(sandboxId),
            new AiSecretProtector(new EphemeralDataProtectionProvider()),
            Options.Create(Settings()),
            NullLogger<AiSandboxLeaseStore>.Instance);
        AiSandboxLease lease = await store.AcquireAsync(Guid.CreateVersion7(), CancellationToken.None);
        await store.NoteAsync(lease.Id, AiSandboxInvocation.Record(
            lease.Id, lease.ConversationId, "read_file", "user", _now.AddMinutes(-2), 100, 0, true), CancellationToken.None);
        await store.NoteAsync(lease.Id, AiSandboxInvocation.Record(
            lease.Id, lease.ConversationId, "execute_script", "user", _now.AddMinutes(-1), 200, 1024, false), CancellationToken.None);
        return lease.Id;
    }

    private AiSandboxMonitoringCollector CreateCollector(
        FakeStore store,
        FakeInventory inventory,
        bool configured = true)
    {
        ServiceCollection services = new();
        _harness.AddAiServices(services);
        IMultiTenantStore<AppTenantInfo> tenantStore = Substitute.For<IMultiTenantStore<AppTenantInfo>>();
        tenantStore.GetAllAsync().Returns([new AppTenantInfo(AiTestHarness.TenantA, AiTestHarness.TenantA)]);
        services.AddSingleton(tenantStore);
        services.AddSingleton(Options.Create(Settings(configured)));
        services.AddSingleton<IAiSecretProtector>(new AiSecretProtector(new EphemeralDataProtectionProvider()));
        services.AddSingleton<IAiSandboxLifecycle>(new FakeLifecycle("lease-only"));
        services.AddSingleton<IAiSandboxInventory>(inventory);
        services.AddSingleton<ILogger<AiSandboxLeaseStore>>(NullLogger<AiSandboxLeaseStore>.Instance);
        services.AddScoped<AiSandboxLeaseStore>();

        ServiceProvider provider = services.BuildServiceProvider();
        return new AiSandboxMonitoringCollector(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(Settings(configured)),
            new FakeDeployment("test"),
            store,
            Substitute.For<IAiSandboxJobHeartbeatRecorder>(),
            new FixedTimeProvider(_now),
            NullLogger<AiSandboxMonitoringCollector>.Instance);
    }

    private static AiOptions Settings(bool configured = true) => new()
    {
        Sandbox = configured
            ? new AiSandboxOptions
            {
                Backend = AiSandboxOptions.AgsxBackend,
                Domain = "sandbox.test",
                ApiKey = "key",
                Template = "base",
                SandboxTimeoutSeconds = 1800,
                IdleGraceSeconds = 900,
            }
            : new AiSandboxOptions(),
    };

    private sealed class FakeDeployment(string id) : IAiSandboxDeploymentIdentity
    {
        public string Id => id;
    }

    private sealed class FakeLifecycle(string sandboxId) : IAiSandboxLifecycle
    {
        public Task<AiSandboxHandle> StartAsync(
            string templateName, TimeSpan lifetime, string clientToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiSandboxHandle(sandboxId, "sandbox.test", DateTimeOffset.UtcNow.Add(lifetime), "token", "0.2.10"));

        public Task RenewAsync(string instanceId, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ReleaseAsync(string instanceId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<AiSandboxQuota> DescribeQuotaAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiSandboxQuota(50, 20, 2, 0));

        public Task SuspendAsync(string instanceId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ResumeAsync(string instanceId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class FakeInventory(IReadOnlyList<AiSandboxProviderInstance> instances) : IAiSandboxInventory
    {
        public int Calls { get; private set; }

        public Exception? Failure { get; init; }

        public Task<IReadOnlyList<AiSandboxProviderInstance>> ListAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return Failure is null
                ? Task.FromResult(instances)
                : Task.FromException<IReadOnlyList<AiSandboxProviderInstance>>(Failure);
        }
    }

    private sealed class FakeStore : IAiSandboxMonitoringStore
    {
        public AiSandboxMonitoringSnapshot? Snapshot { get; private set; }

        public ValueTask<AiSandboxMonitoringSnapshot?> GetAsync(
            string deploymentId,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Snapshot);

        public ValueTask SetAsync(
            string deploymentId,
            AiSandboxMonitoringSnapshot snapshot,
            CancellationToken cancellationToken = default)
        {
            Snapshot = snapshot;
            return ValueTask.CompletedTask;
        }

        public ValueTask<AiSandboxJobHeartbeat?> GetHeartbeatAsync(
            string deploymentId,
            string jobName,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AiSandboxJobHeartbeat?>(null);

        public ValueTask SetHeartbeatAsync(
            string deploymentId,
            AiSandboxJobHeartbeat heartbeat,
            CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }
}
