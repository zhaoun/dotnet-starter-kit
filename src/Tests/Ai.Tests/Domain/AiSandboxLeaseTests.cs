using FSH.Modules.Ai.Domain;

namespace Ai.Tests.Domain;

/// <summary>
/// The lease is the authority on a sandbox's lifetime, so the transitions are guarded: a stale
/// renewal must fail loudly rather than quietly extend something already gone.
/// </summary>
public sealed class AiSandboxLeaseTests
{
    private static readonly DateTime Now = new(2026, 11, 12, 10, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan IdleGrace = TimeSpan.FromMinutes(15);

    [Fact]
    public void Start_Should_Produce_An_Active_Lease_With_A_Known_Expiry()
    {
        AiSandboxLease lease = AiSandboxLease.Start(
            Guid.CreateVersion7(), "agsx", "sbx-1", "sandbox.test", Now, Lifetime, IdleGrace);

        lease.Status.ShouldBe(AiLeaseStatus.Active);
        lease.SandboxId.ShouldBe("sbx-1");
        lease.ExpiresAtUtc.ShouldBe(Now.Add(Lifetime));
        lease.IsPastExpiry(Now).ShouldBeFalse();
        lease.IsPastExpiry(Now.Add(Lifetime)).ShouldBeFalse();
        lease.IsPastExpiry(Now.Add(Lifetime).AddSeconds(1)).ShouldBeTrue();
    }

    [Fact]
    public void Renew_Should_Extend_Expiry_But_Refuse_A_Lease_That_Is_Not_Active()
    {
        AiSandboxLease lease = AiSandboxLease.Start(
            Guid.CreateVersion7(), "agsx", "sbx-1", "sandbox.test", Now, Lifetime, IdleGrace);

        lease.Renew(Now.AddMinutes(2), Lifetime);
        lease.ExpiresAtUtc.ShouldBe(Now.AddMinutes(2).Add(Lifetime));

        lease.Release(Now.AddMinutes(3));
        Should.Throw<InvalidOperationException>(() => lease.Renew(Now.AddMinutes(4), Lifetime));
    }

    [Fact]
    public void Release_Should_Be_Terminal_And_Detach_The_Sandbox()
    {
        AiSandboxLease lease = AiSandboxLease.Start(
            Guid.CreateVersion7(), "agsx", "sbx-1", "sandbox.test", Now, Lifetime, IdleGrace);

        lease.Release(Now.AddMinutes(1));
        lease.Release(Now.AddMinutes(2));

        lease.Status.ShouldBe(AiLeaseStatus.Released);
        lease.SandboxId.ShouldBeNull();
        lease.ReleasedAtUtc.ShouldBe(Now.AddMinutes(1));
    }

    [Fact]
    public void Expire_Should_Keep_The_Sandbox_Id_So_It_Can_Still_Be_Killed()
    {
        // The reaper needs the id to release the vendor-side instance; dropping it here would leak one.
        AiSandboxLease lease = AiSandboxLease.Start(
            Guid.CreateVersion7(), "agsx", "sbx-1", "sandbox.test", Now, Lifetime, IdleGrace);

        lease.Expire(Now.AddMinutes(10));

        lease.Status.ShouldBe(AiLeaseStatus.Expired);
        lease.SandboxId.ShouldBe("sbx-1");
    }

    [Fact]
    public void Attach_Should_Reacquire_A_Released_Lease_Without_Losing_Its_Row()
    {
        AiSandboxLease lease = AiSandboxLease.Start(
            Guid.CreateVersion7(), "agsx", "sbx-1", "sandbox.test", Now, Lifetime, IdleGrace);
        lease.Release(Now.AddMinutes(1));

        lease.Attach("agsx", "sbx-2", "sandbox.test", Now.AddMinutes(2), Lifetime, IdleGrace);

        lease.Status.ShouldBe(AiLeaseStatus.Active);
        lease.SandboxId.ShouldBe("sbx-2");
    }

    [Fact]
    public void BeginRelease_Should_Retain_The_Sandbox_Id_Until_The_Vendor_Confirms_Stop()
    {
        AiSandboxLease lease = AiSandboxLease.Start(
            Guid.CreateVersion7(), "agsx", "sbx-1", "sandbox.test", Now, Lifetime, IdleGrace);

        lease.BeginRelease(Now.AddMinutes(1));

        lease.Status.ShouldBe(AiLeaseStatus.Releasing);
        lease.SandboxId.ShouldBe("sbx-1");
    }

    [Fact]
    public void Every_Transition_Should_Bump_The_Concurrency_Version()
    {
        // Two renewals landing together must not both win: the version is what makes the loser fail.
        AiSandboxLease lease = AiSandboxLease.Start(
            Guid.CreateVersion7(), "agsx", "sbx-1", "sandbox.test", Now, Lifetime, IdleGrace);
        uint initial = lease.Version;

        lease.Renew(Now.AddMinutes(1), Lifetime);
        lease.Version.ShouldBe(initial + 1);

        lease.Expire(Now.AddMinutes(6));
        lease.Version.ShouldBe(initial + 2);
    }

    [Fact]
    public void Start_Should_Reject_An_Empty_Conversation_Or_A_Non_Positive_Lifetime()
    {
        Should.Throw<ArgumentException>(
            () => AiSandboxLease.Start(Guid.Empty, "agsx", "sbx-1", null, Now, Lifetime, IdleGrace));
        Should.Throw<ArgumentOutOfRangeException>(
            () => AiSandboxLease.Start(Guid.CreateVersion7(), "agsx", "sbx-1", null, Now, TimeSpan.Zero, IdleGrace));
    }

    [Fact]
    public void Start_Should_Schedule_The_Parking_Deadline_One_Grace_After_Activity()
    {
        AiSandboxLease lease = AiSandboxLease.Start(
            Guid.CreateVersion7(), "agsx", "sbx-1", "sandbox.test", Now, Lifetime, IdleGrace);

        lease.SuspendDueAtUtc.ShouldBe(Now.Add(IdleGrace));
    }

    [Fact]
    public void An_Activity_Stamp_Should_Push_The_Parking_Deadline_Out()
    {
        // The deadline is derived from the last use, so a conversation that keeps working is never
        // parked mid-turn by a sweep reading a schedule written before that work started.
        AiSandboxLease lease = AiSandboxLease.Start(
            Guid.CreateVersion7(), "agsx", "sbx-1", "sandbox.test", Now, Lifetime, IdleGrace);

        lease.Touch(Now.AddMinutes(14), IdleGrace);

        lease.LastActivityAtUtc.ShouldBe(Now.AddMinutes(14));
        lease.SuspendDueAtUtc.ShouldBe(Now.AddMinutes(14).Add(IdleGrace));
    }

    [Fact]
    public void Suspend_Should_Park_It_And_Resume_Should_Reset_The_Idle_Clock()
    {
        // Waking an environment is work done on the caller's behalf: without a reset clock the sweep
        // would park it again before the turn that woke it is over.
        AiSandboxLease lease = AiSandboxLease.Start(
            Guid.CreateVersion7(), "agsx", "sbx-1", "sandbox.test", Now, Lifetime, IdleGrace);

        lease.Suspend(Now.AddMinutes(20));
        lease.Status.ShouldBe(AiLeaseStatus.Suspended);
        lease.SuspendedAtUtc.ShouldBe(Now.AddMinutes(20));
        lease.SandboxId.ShouldBe("sbx-1");

        lease.Resume(Now.AddMinutes(21), Lifetime, IdleGrace);
        lease.Status.ShouldBe(AiLeaseStatus.Active);
        lease.SuspendedAtUtc.ShouldBeNull();
        lease.LastActivityAtUtc.ShouldBe(Now.AddMinutes(21));
        lease.SuspendDueAtUtc.ShouldBe(Now.AddMinutes(21).Add(IdleGrace));
    }

    [Fact]
    public void Resume_Should_Refuse_A_Lease_That_Is_Not_Suspended()
    {
        AiSandboxLease lease = AiSandboxLease.Start(
            Guid.CreateVersion7(), "agsx", "sbx-1", "sandbox.test", Now, Lifetime, IdleGrace);

        Should.Throw<InvalidOperationException>(() => lease.Resume(Now.AddMinutes(1), Lifetime, IdleGrace));
    }
}