using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services;
using FSH.Modules.Ai.Services.Sandboxes;
using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services.Sandboxes;

/// <summary>
/// Hands out sandbox leases and keeps the vendor from being asked for more sandboxes than the
/// account is allowed. One lease per conversation, updated in place.
///
/// Quota is a gate, not a guess: when the backend publishes no ceiling the gate stays open, and when
/// it does the acquire waits rather than failing. "At capacity" must not become "the turn broke".
/// </summary>
public sealed class AiSandboxLeaseStore(
    AiDbContext db,
    IAiSandboxLifecycle lifecycle,
    IAiSecretProtector protector,
    IOptions<AiOptions> options,
    ILogger<AiSandboxLeaseStore> logger)
{
    /// <summary>How long to wait for capacity before giving up on a turn.</summary>
    private static readonly TimeSpan QueueBudget = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan QueueStep = TimeSpan.FromSeconds(2);

    public AiSandboxOptions Settings => options.Value.Sandbox;

    private TimeSpan Lifetime => TimeSpan.FromSeconds(Settings.SandboxTimeoutSeconds);

    private TimeSpan IdleGrace => TimeSpan.FromSeconds(Settings.IdleGraceSeconds);

    /// <summary>
    /// Return the conversation's lease with a live sandbox attached, creating or replacing one as
    /// needed. Throws only after the queue budget is spent.
    /// </summary>
    public async Task<AiSandboxLease> AcquireAsync(Guid conversationId, CancellationToken cancellationToken = default)
    {
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("A lease needs a conversation.", nameof(conversationId));
        }

        AiSandboxOptions settings = RequireConfigured();
        TimeSpan lifetime = Lifetime;

        AiSandboxLease? lease = await db.AiSandboxLeases
            .FirstOrDefaultAsync(l => l.ConversationId == conversationId, cancellationToken)
            .ConfigureAwait(false);

        if (lease is { Status: AiLeaseStatus.Suspended })
        {
            await ResumeAsync(lease.Id, cancellationToken).ConfigureAwait(false);
            await db.Entry(lease).ReloadAsync(cancellationToken).ConfigureAwait(false);
            return lease;
        }

        if (lease is { Status: AiLeaseStatus.Active } && !lease.IsPastExpiry(DateTime.UtcNow))
        {
            return lease;
        }

        if (lease is { Status: AiLeaseStatus.Releasing }
            || (lease is { Status: AiLeaseStatus.Active or AiLeaseStatus.Expired } && lease.SandboxId is not null))
        {
            await ReleaseAsync(lease.Id, cancellationToken).ConfigureAwait(false);
            await db.Entry(lease).ReloadAsync(cancellationToken).ConfigureAwait(false);
        }

        await WaitForCapacityAsync(cancellationToken).ConfigureAwait(false);

        if (lease is null)
        {
            lease = AiSandboxLease.CreatePending(conversationId, settings.Backend!.Trim(), DateTime.UtcNow);
            await db.AiSandboxLeases.AddAsync(lease, cancellationToken).ConfigureAwait(false);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        string clientToken = $"ai-{lease.Id:N}-{lease.Version}";
        AiSandboxHandle handle = await lifecycle
            .StartAsync(settings.Template!.Trim(), lifetime, clientToken, cancellationToken).ConfigureAwait(false);
        DateTime now = DateTime.UtcNow;
        lease.Attach(settings.Backend!.Trim(), handle.InstanceId, handle.Domain, now, lifetime, IdleGrace);
        lease.SetExecutionCredential(protector.Protect(handle.EnvdToken), handle.EnvdVersion);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return lease;
    }

    /// <summary>
    /// Rebuild what the execution hop needs for a lease's sandbox. The credential is decrypted here
    /// and nowhere else, so a database dump does not hand over access to the sandbox.
    /// </summary>
    public async Task<AiSandbox?> OpenAsync(Guid leaseId, CancellationToken cancellationToken = default)
    {
        AiSandboxLease? lease = await db.AiSandboxLeases
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == leaseId, cancellationToken).ConfigureAwait(false);

        if (lease is not { Status: AiLeaseStatus.Active } || lease.SandboxId is null)
        {
            return null;
        }

        return new AiSandbox(
            lease.SandboxId,
            lease.SandboxDomain,
            protector.Unprotect(lease.ProtectedEnvdToken),
            lease.EnvdVersion ?? string.Empty,
            null);
    }

    /// <summary>
    /// Record one invocation and mark the lease as still being used. Metering and activity belong
    /// together: a lease nobody calls is the one that stops being renewed.
    /// </summary>
    public async Task NoteAsync(Guid leaseId, AiSandboxInvocation invocation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);

        AiSandboxLease? lease = await db.AiSandboxLeases
            .FirstOrDefaultAsync(l => l.Id == leaseId, cancellationToken).ConfigureAwait(false);
        if (lease is null)
        {
            return;
        }

        lease.Touch(DateTime.UtcNow, IdleGrace);
        await db.AiSandboxInvocations.AddAsync(invocation, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps an active lease alive for one in-flight tool operation. The idle reaper must not park a
    /// sandbox while a command or file transfer is still running, even when the operation exceeds the
    /// normal idle grace.
    /// </summary>
    public async Task KeepAliveAsync(Guid leaseId, TimeSpan duration, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);

        AiSandboxLease? lease = await db.AiSandboxLeases
            .FirstOrDefaultAsync(l => l.Id == leaseId, cancellationToken)
            .ConfigureAwait(false);
        if (lease is not { Status: AiLeaseStatus.Active })
        {
            return;
        }

        lease.Touch(DateTime.UtcNow, duration);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Push the expiry out before the vendor reclaims the sandbox.</summary>
    public async Task<bool> RenewAsync(Guid leaseId, CancellationToken cancellationToken = default)
    {
        AiSandboxLease? lease = await db.AiSandboxLeases
            .FirstOrDefaultAsync(l => l.Id == leaseId, cancellationToken).ConfigureAwait(false);

        if (lease is not { Status: AiLeaseStatus.Active })
        {
            return false;
        }

        TimeSpan lifetime = Lifetime;
        if (lease.SandboxId is not null)
        {
            await lifecycle.RenewAsync(lease.SandboxId, lifetime, cancellationToken).ConfigureAwait(false);
        }

        lease.Renew(DateTime.UtcNow, lifetime);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Suspend a sandbox so an idle one stops costing compute. Refuses on a backend without the
    /// capability: a silent no-op would look like it worked while the bill kept running.
    ///
    /// A pause takes a paused slot and the account caps those too, so the oldest parked leases are
    /// released first when there is no room left. Otherwise the freshest work would be the one
    /// rebuilding an environment while abandoned sandboxes kept the cheap seats.
    /// </summary>
    public async Task SuspendAsync(Guid leaseId, CancellationToken cancellationToken = default)
    {
        if (Settings.ResolveCapabilities().Pause != AiSandboxSupport.Supported)
        {
            throw new NotSupportedException("This sandbox backend cannot suspend an instance.");
        }

        AiSandboxLease? lease = await db.AiSandboxLeases
            .FirstOrDefaultAsync(l => l.Id == leaseId, cancellationToken).ConfigureAwait(false);
        if (lease is not { Status: AiLeaseStatus.Active } || lease.SandboxId is null)
        {
            return;
        }

        await MakePausedRoomAsync(cancellationToken).ConfigureAwait(false);
        await lifecycle.SuspendAsync(lease.SandboxId, cancellationToken).ConfigureAwait(false);
        lease.Suspend(DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Release parked leases until one more pause fits under the account's paused ceiling. A ceiling
    /// the backend does not publish leaves nothing to enforce.
    /// </summary>
    private async Task MakePausedRoomAsync(CancellationToken cancellationToken)
    {
        AiSandboxQuota quota = await lifecycle.DescribeQuotaAsync(cancellationToken).ConfigureAwait(false);
        long? ceiling = quota.MaxPausedInstances;
        if (ceiling is null or <= 0)
        {
            return;
        }

        long parked = quota.PausedInUse
            ?? await db.AiSandboxLeases
                .LongCountAsync(l => l.Status == AiLeaseStatus.Suspended, cancellationToken)
                .ConfigureAwait(false);

        while (parked >= ceiling)
        {
            AiSandboxLease? oldest = await db.AiSandboxLeases
                .Where(l => l.Status == AiLeaseStatus.Suspended)
                .OrderBy(l => l.SuspendedAtUtc)
                .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (oldest is null)
            {
                return;
            }

            await ReleaseAsync(oldest.Id, cancellationToken).ConfigureAwait(false);
            parked--;
        }
    }

    /// <summary>Bring a suspended sandbox back, keeping its workspace.</summary>
    public async Task ResumeAsync(Guid leaseId, CancellationToken cancellationToken = default)
    {
        AiSandboxLease? lease = await db.AiSandboxLeases
            .FirstOrDefaultAsync(l => l.Id == leaseId, cancellationToken).ConfigureAwait(false);
        if (lease is not { Status: AiLeaseStatus.Suspended } || lease.SandboxId is null)
        {
            return;
        }

        TimeSpan lifetime = Lifetime;
        await lifecycle.ResumeAsync(lease.SandboxId, cancellationToken).ConfigureAwait(false);
        lease.Resume(DateTime.UtcNow, lifetime, IdleGrace);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Let the sandbox go. Idempotent: releasing twice is not an error.</summary>
    public async Task ReleaseAsync(Guid leaseId, CancellationToken cancellationToken = default)
    {
        AiSandboxLease? lease = await db.AiSandboxLeases
            .FirstOrDefaultAsync(l => l.Id == leaseId, cancellationToken).ConfigureAwait(false);
        if (lease is null or { Status: AiLeaseStatus.Released })
        {
            return;
        }

        string? sandboxId = lease.SandboxId;
        if (sandboxId is null)
        {
            if (lease.Status is AiLeaseStatus.Pending)
            {
                throw new InvalidOperationException("The sandbox creation is still pending.");
            }

            lease.Release(DateTime.UtcNow);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        lease.BeginRelease(DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await lifecycle.ReleaseAsync(sandboxId, cancellationToken).ConfigureAwait(false);
        lease.Release(DateTime.UtcNow);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Wait while the account is at its sandbox ceiling. Unknown quota means no ceiling is published,
    /// which is not the same as unlimited — it just leaves nothing to enforce.
    /// </summary>
    private async Task WaitForCapacityAsync(CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow.Add(QueueBudget);

        while (DateTime.UtcNow < deadline)
        {
            AiSandboxQuota quota = await lifecycle.DescribeQuotaAsync(cancellationToken).ConfigureAwait(false);
            long? ceiling = quota.MaxConcurrentInstances;
            long? inUse = quota.InUse;

            if (ceiling is null or <= 0 || inUse is null || inUse < ceiling)
            {
                return;
            }

            if (logger.IsEnabled(LogLevel.Warning))
            {
                logger.LogWarning(
                    "Sandbox account is at its ceiling ({InUse}/{Ceiling}); waiting for capacity",
                    inUse, ceiling);
            }

            await Task.Delay(QueueStep, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            "The sandbox account is at capacity and no slot freed up; try again shortly.");
    }

    private AiSandboxOptions RequireConfigured()
    {
        AiSandboxOptions settings = Settings;
        return settings.IsConfigured
            ? settings
            : throw new InvalidOperationException("No sandbox is configured.");
    }

}