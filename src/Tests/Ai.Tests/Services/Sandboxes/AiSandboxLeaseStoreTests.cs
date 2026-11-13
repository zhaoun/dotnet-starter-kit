using Ai.Tests.Support;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services.Sandboxes;
using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.DataProtection;
using FSH.Modules.Ai.Services;
using Microsoft.Extensions.Options;

namespace Ai.Tests.Services.Sandboxes;

/// <summary>
/// The store exists to stop two things: a conversation leaking a second sandbox, and a turn dying
/// because the account is momentarily at its ceiling.
/// </summary>
public sealed class AiSandboxLeaseStoreTests
{
    private readonly AiTestHarness _harness = new();

    [Fact]
    public async Task Acquire_Should_Create_One_Lease_And_Reuse_It_While_It_Is_Live()
    {
        await using AiDbContext db = _harness.CreateContext();
        FakeLifecycle lifecycle = new();
        AiSandboxLeaseStore store = Store(db, lifecycle);
        Guid conversationId = Guid.CreateVersion7();

        AiSandboxLease first = await store.AcquireAsync(conversationId, CancellationToken.None);
        AiSandboxLease second = await store.AcquireAsync(conversationId, CancellationToken.None);

        first.Id.ShouldBe(second.Id);
        first.Status.ShouldBe(AiLeaseStatus.Active);
        first.SandboxId.ShouldNotBeNull();
    }

    [Fact]
    public async Task Release_Should_Detach_The_Sandbox_And_Be_Safe_To_Repeat()
    {
        await using AiDbContext db = _harness.CreateContext();
        FakeLifecycle lifecycle = new();
        AiSandboxLeaseStore store = Store(db, lifecycle);
        Guid conversationId = Guid.CreateVersion7();

        AiSandboxLease lease = await store.AcquireAsync(conversationId, CancellationToken.None);
        await store.ReleaseAsync(lease.Id, CancellationToken.None);
        await store.ReleaseAsync(lease.Id, CancellationToken.None);

        List<AiSandboxLease> all = await db.AiSandboxLeases.AsNoTracking().ToListAsync();
        all.Single(l => l.Id == lease.Id).Status.ShouldBe(AiLeaseStatus.Released);
        lifecycle.Released.ShouldBe(1);
    }

    [Fact]
    public async Task Acquire_Should_Wait_For_A_Free_Slot_Rather_Than_Fail()
    {
        // "At capacity" must not become "the turn broke": the gate waits for a slot to free up.
        await using AiDbContext db = _harness.CreateContext();
        FakeLifecycle lifecycle = new() { MaxConcurrent = 1, InUse = 1 };
        AiSandboxLeaseStore store = Store(db, lifecycle);

        Task<AiSandboxLease> acquire = store.AcquireAsync(Guid.CreateVersion7(), CancellationToken.None);

        // The gate is polling; free the slot before its budget runs out.
        await Task.Delay(300);
        lifecycle.InUse = 0;

        AiSandboxLease lease = await acquire;
        lease.Status.ShouldBe(AiLeaseStatus.Active);
        lifecycle.QuotaReads.ShouldBeGreaterThan(1);
    }


    [Fact]
    public async Task Suspending_Should_Be_Refused_Where_The_Backend_Cannot_Pause()
    {
        // A silent no-op would look like it worked while the bill kept running.
        await using AiDbContext db = _harness.CreateContext();
        FakeLifecycle lifecycle = new();
        AiSandboxLeaseStore store = Store(db, lifecycle, pause: false);
        AiSandboxLease lease = await store.AcquireAsync(Guid.CreateVersion7(), CancellationToken.None);

        await Should.ThrowAsync<NotSupportedException>(
            () => store.SuspendAsync(lease.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Suspending_And_Resuming_Should_Keep_The_Sandbox_And_Its_Workspace()
    {
        await using AiDbContext db = _harness.CreateContext();
        FakeLifecycle lifecycle = new();
        AiSandboxLeaseStore store = Store(db, lifecycle, pause: true);
        Guid conversationId = Guid.CreateVersion7();
        AiSandboxLease lease = await store.AcquireAsync(conversationId, CancellationToken.None);

        await store.SuspendAsync(lease.Id, CancellationToken.None);
        List<AiSandboxLease> all = await db.AiSandboxLeases.AsNoTracking().ToListAsync();
        all.Single().Status.ShouldBe(AiLeaseStatus.Suspended);
        all.Single().SandboxId.ShouldNotBeNull();
        lifecycle.Suspended.ShouldBe(1);

        // Waking it back up must reuse the same sandbox, not build a second one.
        AiSandboxLease woken = await store.AcquireAsync(conversationId, CancellationToken.None);
        woken.Status.ShouldBe(AiLeaseStatus.Active);
        woken.SandboxId.ShouldBe(lease.SandboxId);
        lifecycle.Resumed.ShouldBe(1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Suspending_Should_Release_The_Oldest_Parked_Lease_When_Paused_Slots_Are_Full(
        bool vendorPublishesUsage)
    {
        // Paused slots are capped as well. Keeping the abandoned ones would mean the freshest work
        // is the one paying for compute again — the opposite of what parking is for. The vendor's own
        // count is authoritative; where it publishes none, our own parked rows are what can be counted.
        await using AiDbContext db = _harness.CreateContext();
        FakeLifecycle lifecycle = new() { MaxPaused = 1, PausedInUse = vendorPublishesUsage ? 1 : null };
        AiSandboxLeaseStore store = Store(db, lifecycle, pause: true);
        Guid parked = Guid.CreateVersion7();
        Guid next = Guid.CreateVersion7();

        AiSandboxLease first = await store.AcquireAsync(parked, CancellationToken.None);
        await store.SuspendAsync(first.Id, CancellationToken.None);
        AiSandboxLease second = await store.AcquireAsync(next, CancellationToken.None);
        await store.SuspendAsync(second.Id, CancellationToken.None);

        List<AiSandboxLease> all = await db.AiSandboxLeases.AsNoTracking().ToListAsync();
        all.Single(l => l.Id == first.Id).Status.ShouldBe(AiLeaseStatus.Released);
        all.Single(l => l.Id == second.Id).Status.ShouldBe(AiLeaseStatus.Suspended);
        lifecycle.Released.ShouldBe(1);
        lifecycle.Suspended.ShouldBe(2);
    }

    private static AiSandboxLeaseStore Store(
        AiDbContext db, FakeLifecycle lifecycle, bool pause = true)
    {
        AiOptions options = new()
        {
            Sandbox = new AiSandboxOptions
            {
                Backend = AiSandboxOptions.AgsxBackend,
                Domain = "sandbox.test",
                ApiKey = "sbx-test",
                Template = "base",
                SandboxTimeoutSeconds = 300,
                Capabilities = new AiSandboxCapabilityOptions
                {
                    Pause = pause ? AiSandboxSupport.Supported : AiSandboxSupport.Absent,
                },
            },
        };

        return new AiSandboxLeaseStore(
            db,
            lifecycle,
            new AiSecretProtector(new EphemeralDataProtectionProvider()),
            Options.Create(options),
            NullLogger<AiSandboxLeaseStore>.Instance);
    }

    private sealed class FakeLifecycle : IAiSandboxLifecycle
    {
        public int Started { get; private set; }

        public int Released { get; private set; }

        public int QuotaReads { get; private set; }

        public int MaxConcurrent { get; set; }

        public int InUse { get; set; }

        public Task<AiSandboxHandle> StartAsync(
            string templateName, TimeSpan lifetime, CancellationToken cancellationToken = default)
        {
            Started++;
            return Task.FromResult(new AiSandboxHandle($"sbx-{Started}", "sandbox.test", DateTimeOffset.UtcNow.Add(lifetime), "sit-1", "0.2.10"));
        }

        public Task RenewAsync(
            string instanceId, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ReleaseAsync(string instanceId, CancellationToken cancellationToken = default)
        {
            Released++;
            return Task.CompletedTask;
        }

        public Task<AiSandboxQuota> DescribeQuotaAsync(CancellationToken cancellationToken = default)
        {
            QuotaReads++;
            return Task.FromResult(new AiSandboxQuota(MaxConcurrent, MaxPaused, InUse, PausedInUse));
        }

        public int MaxPaused { get; set; }

        public long? PausedInUse { get; set; }

        public int Suspended { get; private set; }

        public int Resumed { get; private set; }

        public Task SuspendAsync(string instanceId, CancellationToken cancellationToken = default)
        {
            Suspended++;
            return Task.CompletedTask;
        }

        public Task ResumeAsync(string instanceId, CancellationToken cancellationToken = default)
        {
            Resumed++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task The_Execution_Token_Should_Be_CipherText_In_The_Database()
    {
        // A database dump must not hand over access to the sandbox. The credential is decrypted at
        // the point of use and nowhere else.
        await using AiDbContext db = _harness.CreateContext();
        FakeLifecycle lifecycle = new();
        AiSandboxLeaseStore store = Store(db, lifecycle);
        Guid conversationId = Guid.CreateVersion7();

        AiSandboxLease lease = await store.AcquireAsync(conversationId, CancellationToken.None);

        List<AiSandboxLease> all = await db.AiSandboxLeases.AsNoTracking().ToListAsync();
        AiSandboxLease stored = all.Single(l => l.Id == lease.Id);
        stored.ProtectedEnvdToken.ShouldNotBeNull();
        stored.ProtectedEnvdToken.ShouldNotContain("sit-1");

        AiSandbox? opened = await store.OpenAsync(lease.Id, CancellationToken.None);
        opened.ShouldNotBeNull();
        opened.EnvdAccessToken.ShouldBe("sit-1");
        opened.EnvdVersion.ShouldBe("0.2.10");
    }

    [Fact]
    public async Task A_Released_Lease_Should_Not_Hand_Out_An_Execution_Token()
    {
        await using AiDbContext db = _harness.CreateContext();
        FakeLifecycle lifecycle = new();
        AiSandboxLeaseStore store = Store(db, lifecycle);

        AiSandboxLease lease = await store.AcquireAsync(Guid.CreateVersion7(), CancellationToken.None);
        await store.ReleaseAsync(lease.Id, CancellationToken.None);

        (await store.OpenAsync(lease.Id, CancellationToken.None)).ShouldBeNull();
    }
}
