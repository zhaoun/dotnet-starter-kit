using Ai.Tests.Support;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Jobs;
using FSH.Modules.Ai.Services;
using FSH.Modules.Ai.Services.Sandboxes;
using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using FSH.Modules.Ai.Services.Sandboxes.Monitoring;
using Finbuckle.MultiTenant.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Jobs;

/// <summary>
/// The idle policy lives here: a conversation that stops calling tools must stop paying. Where the
/// backend can pause, an idle sandbox is parked — the workspace survives and the compute stops.
/// Where it cannot, the sandbox is released outright. The sweep is what makes that true rather than
/// a promise in a comment.
/// </summary>
public sealed class SandboxReaperJobTests
{
    private readonly AiTestHarness _harness = new();

    [Fact]
    public async Task An_Idle_Lease_Should_Be_Parked_Rather_Than_Kept_Billing()
    {
        // Idle for longer than the grace, yet nowhere near its expiry: waiting for the vendor's own clock would tie the cost policy to the
        // safety net and leave an unused sandbox billing until then.
        FakeLifecycle lifecycle = new();
        AiOptions options = Settings(pause: true);
        await SeedAsync(lifecycle, options, DateTime.UtcNow.AddMinutes(-20), DateTime.UtcNow.AddMinutes(20));

        await RunJobAsync(lifecycle, options);

        lifecycle.Suspended.ShouldContain("sbx-1");
        lifecycle.Released.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_Idle_Lease_Should_Be_Released_Where_The_Backend_Cannot_Pause()
    {
        // Without pause there is nothing to keep but the bill, so the sandbox goes instead of being
        // held for a wake-up that cannot happen.
        FakeLifecycle lifecycle = new();
        AiOptions options = Settings(pause: false);
        await SeedAsync(lifecycle, options, DateTime.UtcNow.AddMinutes(-20), DateTime.UtcNow.AddMinutes(20));

        await RunJobAsync(lifecycle, options);

        lifecycle.Released.ShouldContain("sbx-1");
        lifecycle.Suspended.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_Stale_Pending_Lease_Should_Be_Released_Without_Calling_The_Vendor()
    {
        // Arrange
        FakeLifecycle lifecycle = new();
        AiOptions options = Settings(pause: true);
        await using (AiDbContext db = _harness.CreateContext())
        {
            AiSandboxLease pending = AiSandboxLease.CreatePending(
                Guid.CreateVersion7(), AiSandboxOptions.AgsxBackend, DateTime.UtcNow.AddHours(-2));
            db.AiSandboxLeases.Add(pending);
            await db.SaveChangesAsync(CancellationToken.None);
        }

        // Act
        await RunJobAsync(lifecycle, options);

        // Assert
        (await LoadAsync()).Single().Status.ShouldBe(AiLeaseStatus.Released);
        lifecycle.ReleaseAttempts.ShouldBe(0);
    }

    [Fact]
    public async Task A_Releasing_Lease_Should_Be_Retried_After_A_Vendor_Stop_Failure()
    {
        // Arrange
        FakeLifecycle lifecycle = new() { ReleaseException = new HttpRequestException("stop failed") };
        AiOptions options = Settings(pause: false);
        Guid leaseId = await SeedAsync(lifecycle, options, DateTime.UtcNow.AddMinutes(-20), DateTime.UtcNow.AddMinutes(20));

        // Act
        await RunJobAsync(lifecycle, options);
        AiSandboxLease releasing = (await LoadAsync()).Single(l => l.Id == leaseId);
        await RunJobAsync(lifecycle, options);

        // Assert
        releasing.Status.ShouldBe(AiLeaseStatus.Releasing);
        releasing.SandboxId.ShouldBe("sbx-1");
        (await LoadAsync()).Single(l => l.Id == leaseId).Status.ShouldBe(AiLeaseStatus.Released);
        lifecycle.ReleaseAttempts.ShouldBe(2);
    }

    [Fact]
    public async Task A_Parked_Lease_Should_Be_Released_When_The_Retention_Window_Is_Over()
    {
        // A parked sandbox holds a paused slot. Keeping one forever would let abandoned
        // conversations crowd out the live ones, so the workspace is kept for a while and then let go.
        FakeLifecycle lifecycle = new();
        AiOptions options = Settings(pause: true);
        await SeedParkedAsync(lifecycle, options, beyondRetention: true);

        await RunJobAsync(lifecycle, options);

        (await LoadAsync()).Single().Status.ShouldBe(AiLeaseStatus.Released);
        lifecycle.Released.ShouldContain("sbx-1");
    }

    [Fact]
    public async Task A_Parked_Lease_Inside_Its_Retention_Window_Should_Keep_Its_Workspace()
    {
        // Parking buys the user time to come back to their files. Releasing on the idle grace alone
        // would make the pause worth almost nothing: the workspace would go minutes after it stopped.
        FakeLifecycle lifecycle = new();
        AiOptions options = Settings(pause: true);
        await SeedParkedAsync(lifecycle, options, beyondRetention: false);

        await RunJobAsync(lifecycle, options);

        lifecycle.Released.ShouldBeEmpty();
        (await LoadAsync()).Single().Status.ShouldBe(AiLeaseStatus.Suspended);
    }

    [Fact]
    public async Task A_Recently_Used_Lease_Should_Keep_Its_Sandbox()
    {
        FakeLifecycle lifecycle = new();
        AiOptions options = Settings(pause: true);
        Guid leaseId = await SeedAsync(
            lifecycle,
            options,
            DateTime.UtcNow.AddMinutes(-1),
            DateTime.UtcNow.AddMinutes(20));

        await RunJobAsync(lifecycle, options);

        lifecycle.Released.ShouldBeEmpty();
        lifecycle.Suspended.ShouldBeEmpty();
        (await LoadAsync()).Single(l => l.Id == leaseId).Status.ShouldBe(AiLeaseStatus.Active);
    }

    private async Task<Guid> SeedAsync(
        FakeLifecycle lifecycle, AiOptions options, DateTime lastActivity, DateTime expiresAtUtc)
    {
        await using AiDbContext db = _harness.CreateContext();
        AiSandboxLeaseStore store = Store(db, lifecycle, options);
        Guid conversationId = Guid.CreateVersion7();

        AiSandboxLease lease = await store.AcquireAsync(conversationId, CancellationToken.None);

        // Backdate the stamps: they are all written "now" when the lease is acquired. The parking
        // deadline travels with the activity stamp, so the two move together here too.
        AiSandboxLease tracked = await db.AiSandboxLeases.SingleAsync(l => l.Id == lease.Id);
        db.Entry(tracked).Property(l => l.LastActivityAtUtc).CurrentValue = lastActivity;
        db.Entry(tracked).Property(l => l.SuspendDueAtUtc).CurrentValue =
            lastActivity.AddSeconds(options.Sandbox.IdleGraceSeconds);
        db.Entry(tracked).Property(l => l.ExpiresAtUtc).CurrentValue = expiresAtUtc;
        await db.SaveChangesAsync();

        AiSandboxLease seeded = (await LoadAsync()).Single(l => l.Id == lease.Id);
        seeded.Status.ShouldBe(AiLeaseStatus.Active);
        seeded.LastActivityAtUtc.ShouldBe(lastActivity);
        seeded.ExpiresAtUtc.ShouldBe(expiresAtUtc);
        return lease.Id;
    }

    private async Task<Guid> SeedParkedAsync(FakeLifecycle lifecycle, AiOptions options, bool beyondRetention)
    {
        await using AiDbContext db = _harness.CreateContext();
        AiSandboxLeaseStore store = Store(db, lifecycle, options);
        AiSandboxLease lease = await store.AcquireAsync(Guid.CreateVersion7(), CancellationToken.None);
        await store.SuspendAsync(lease.Id, CancellationToken.None);

        // Parked just inside or just outside the retention window.
        int offset = options.Sandbox.SuspendRetentionSeconds + (beyondRetention ? 60 : -60);
        AiSandboxLease tracked = await db.AiSandboxLeases.SingleAsync(l => l.Id == lease.Id);
        db.Entry(tracked).Property(l => l.SuspendedAtUtc).CurrentValue = DateTime.UtcNow.AddSeconds(-offset);
        await db.SaveChangesAsync();
        return lease.Id;
    }

    private async Task<List<AiSandboxLease>> LoadAsync()
    {
        await using AiDbContext db = _harness.CreateContext();
        return await db.AiSandboxLeases.AsNoTracking().ToListAsync();
    }

    private async Task RunJobAsync(FakeLifecycle lifecycle, AiOptions options)
    {
        var services = new ServiceCollection();
        _harness.AddAiServices(services);

        var tenantStore = Substitute.For<IMultiTenantStore<AppTenantInfo>>();
        tenantStore.GetAllAsync().Returns([new AppTenantInfo(AiTestHarness.TenantA, AiTestHarness.TenantA)]);
        services.AddSingleton(tenantStore);
        services.AddSingleton(Options.Create(options));
        services.AddSingleton<IAiSecretProtector>(new AiSecretProtector(new EphemeralDataProtectionProvider()));
        services.AddSingleton<IAiSandboxLifecycle>(lifecycle);
        services.AddSingleton<ILogger<AiSandboxLeaseStore>>(NullLogger<AiSandboxLeaseStore>.Instance);
        services.AddScoped<AiSandboxLeaseStore>();

        await using ServiceProvider provider = services.BuildServiceProvider();
        var job = new SandboxReaperJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Substitute.For<IAiSandboxJobHeartbeatRecorder>(),
            Substitute.For<ILogger<SandboxReaperJob>>());

        await job.RunAsync(CancellationToken.None);
    }

    private static AiOptions Settings(bool pause) => new()
    {
        Sandbox = new AiSandboxOptions
        {
            Backend = AiSandboxOptions.AgsxBackend,
            Domain = "sandbox.test",
            ApiKey = "sbx-test",
            Template = "base",
            SandboxTimeoutSeconds = 1800,
            IdleGraceSeconds = 900,
            SuspendRetentionSeconds = 14400,
            Capabilities = new AiSandboxCapabilityOptions
            {
                Pause = pause ? AiSandboxSupport.Supported : AiSandboxSupport.Absent,
            },
        },
    };

    private static AiSandboxLeaseStore Store(AiDbContext db, FakeLifecycle lifecycle, AiOptions options) =>
        new(db, lifecycle, new AiSecretProtector(new EphemeralDataProtectionProvider()),
            Options.Create(options), NullLogger<AiSandboxLeaseStore>.Instance);

    private sealed class FakeLifecycle : IAiSandboxLifecycle
    {
        public List<string> Released { get; } = [];

        public List<string> Suspended { get; } = [];

        public int ReleaseAttempts { get; private set; }

        public Exception? ReleaseException { get; set; }

        public Task<AiSandboxHandle> StartAsync(
            string templateName, TimeSpan lifetime, string clientToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiSandboxHandle("sbx-1", "sandbox.test", DateTimeOffset.UtcNow.Add(lifetime), "sit-1", "0.2.10"));

        public Task RenewAsync(string instanceId, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ReleaseAsync(string instanceId, CancellationToken cancellationToken = default)
        {
            ReleaseAttempts++;
            if (ReleaseException is { } releaseException)
            {
                ReleaseException = null;
                throw releaseException;
            }

            Released.Add(instanceId);
            return Task.CompletedTask;
        }

        public Task<AiSandboxQuota> DescribeQuotaAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiSandboxQuota(null, null, null, null));

        public Task SuspendAsync(string instanceId, CancellationToken cancellationToken = default)
        {
            Suspended.Add(instanceId);
            return Task.CompletedTask;
        }

        public Task ResumeAsync(string instanceId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }
}