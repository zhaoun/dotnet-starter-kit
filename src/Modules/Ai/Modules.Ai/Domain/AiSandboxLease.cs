using FSH.Framework.Core.Domain;

namespace FSH.Modules.Ai.Domain;

/// <summary>
/// The lease states a sandbox moves through. Suspended is reachable only on a backend whose pause
/// capability is Supported; anywhere else an idle lease is released instead of parked.
/// </summary>
public enum AiLeaseStatus
{
    /// <summary>A lease row exists but no sandbox is attached yet.</summary>
    Pending = 0,

    /// <summary>A sandbox is attached and its expiry is known.</summary>
    Active = 1,

    /// <summary>
    /// The sandbox is paused: compute stops, the workspace survives. Only reachable on a backend
    /// whose <c>Pause</c> capability is Supported.
    /// </summary>
    Suspended = 2,

    /// <summary>The sandbox outlived its expiry and was reclaimed.</summary>
    Expired = 3,

    /// <summary>The caller let it go, or the reaper cleaned it up. Terminal.</summary>
    Released = 4,

    /// <summary>The vendor stop is in progress or awaiting retry. The sandbox id is retained.</summary>
    Releasing = 5,
}

/// <summary>
/// A conversation's sandbox, and the authority on how long it may live.
///
/// One row per conversation, updated in place: the unique index is what stops two callers racing to
/// acquire and leaking one sandbox each. The row survives a released sandbox so re-acquiring is an
/// update rather than a second row.
/// </summary>
public sealed class AiSandboxLease : BaseEntity<Guid>
{
    public Guid ConversationId { get; private set; }

    public string Backend { get; private set; } = default!;

    /// <summary>The vendor's instance id, null while no sandbox is attached.</summary>
    public string? SandboxId { get; private set; }

    /// <summary>The sandbox's own domain, needed to reach its execution endpoint.</summary>
    public string? SandboxDomain { get; private set; }

    /// <summary>
    /// The execution token, stored as ciphertext through <c>IAiSecretProtector</c>. Named for what it
    /// is rather than for what is stored, matching <c>AiProviderOptions.ProtectedApiKey</c>: a token is
    /// a runtime credential, and a database dump must not hand it over. It is cleared with the sandbox.
    /// </summary>
    public string? ProtectedEnvdToken { get; private set; }

    /// <summary>
    /// The sandbox's own agent version. It decides the execution hop's auth header: below 0.4.0 the
    /// vendor expects a basic-auth user, above it none. Not a secret, but not guessable either.
    /// </summary>
    public string? EnvdVersion { get; private set; }

    public AiLeaseStatus Status { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>When the vendor will reclaim the sandbox unless renewed before then.</summary>
    public DateTime ExpiresAtUtc { get; private set; }

    public DateTime? LastRenewedAtUtc { get; private set; }

    /// <summary>
    /// When a command last ran. Without pause there is no cheap way to keep an idle sandbox, so a
    /// lease that stops being used stops being renewed and is reaped — otherwise an abandoned
    /// conversation would bill for days.
    /// </summary>
    public DateTime? LastActivityAtUtc { get; private set; }

    /// <summary>
    /// When the idle policy parks it. Every activity stamp pushes it out, so "when does this go
    /// quiet" lives on the row instead of being recomputed from a setting the row never saw.
    /// </summary>
    public DateTime SuspendDueAtUtc { get; private set; }

    /// <summary>
    /// When the current suspension started; null while the sandbox is not suspended. The retention
    /// clock runs from here: a paused sandbox costs no compute but it does hold a paused slot, so it
    /// is kept for one idle grace and then released.
    /// </summary>
    public DateTime? SuspendedAtUtc { get; private set; }

    public DateTime? ReleasedAtUtc { get; private set; }

    /// <summary>Guards concurrent transitions: two renewals racing must not both win.</summary>
    public uint Version { get; private set; }

    private AiSandboxLease() { }

    public static AiSandboxLease CreatePending(Guid conversationId, string backend, DateTime now)
    {
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("A lease needs a conversation.", nameof(conversationId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(backend);
        return new AiSandboxLease
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversationId,
            Backend = backend,
            Status = AiLeaseStatus.Pending,
            CreatedAtUtc = now,
            ExpiresAtUtc = now,
        };
    }

    public static AiSandboxLease Start(
        Guid conversationId,
        string backend,
        string sandboxId,
        string? sandboxDomain,
        DateTime now,
        TimeSpan lifetime,
        TimeSpan idleGrace)
    {
        if (conversationId == Guid.Empty)
        {
            throw new ArgumentException("A lease needs a conversation.", nameof(conversationId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxId);
        if (lifetime <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime), "A lease lifetime must be positive.");
        }

        AiSandboxLease lease = new()
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversationId,
            Backend = backend,
            SandboxId = sandboxId,
            SandboxDomain = sandboxDomain,
            Status = AiLeaseStatus.Active,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(lifetime),
            LastRenewedAtUtc = now,
        };
        lease.MarkActivity(now, idleGrace);
        return lease;
    }

    /// <summary>Attach a new sandbox to a lease that has none, or replace one that was reclaimed.</summary>
    public void Attach(
        string backend,
        string sandboxId,
        string? sandboxDomain,
        DateTime now,
        TimeSpan lifetime,
        TimeSpan idleGrace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sandboxId);
        Backend = backend;
        SandboxId = sandboxId;
        SandboxDomain = sandboxDomain;
        Status = AiLeaseStatus.Active;
        ExpiresAtUtc = now.Add(lifetime);
        LastRenewedAtUtc = now;
        SuspendedAtUtc = null;
        MarkActivity(now, idleGrace);
        Version++;
    }

    /// <summary>Push the expiry out. A renewal past the vendor's ceiling is the vendor's to shorten.</summary>
    public void Renew(DateTime now, TimeSpan lifetime)
    {
        if (Status is not AiLeaseStatus.Active)
        {
            throw new InvalidOperationException($"Only an active lease renews, not {Status}.");
        }

        ExpiresAtUtc = now.Add(lifetime);
        LastRenewedAtUtc = now;
        Version++;
    }

    public void BeginRelease(DateTime now)
    {
        if (Status is AiLeaseStatus.Released)
        {
            return;
        }

        if (Status is not AiLeaseStatus.Releasing)
        {
            Status = AiLeaseStatus.Releasing;
            Version++;
        }

        ReleasedAtUtc = now;
    }

    /// <summary>The caller let it go. Terminal: the row stays so re-acquiring is an update.</summary>
    public void Release(DateTime now)
    {
        if (Status is AiLeaseStatus.Released)
        {
            return;
        }

        Status = AiLeaseStatus.Released;
        SandboxId = null;
        SandboxDomain = null;
        ProtectedEnvdToken = null;
        EnvdVersion = null;
        SuspendedAtUtc = null;
        ExpiresAtUtc = now;
        ReleasedAtUtc = now;
        Version++;
    }

    /// <summary>
    /// Stop paying for compute while keeping the workspace. Only on a backend that supports it —
    /// suspending elsewhere would look like it worked while the bill kept running. The renewal clock
    /// stops here; how long the workspace is kept is decided from <see cref="SuspendedAtUtc"/>.
    /// </summary>
    public void Suspend(DateTime now)
    {
        if (Status is not AiLeaseStatus.Active)
        {
            throw new InvalidOperationException($"Only an active lease suspends, not {Status}.");
        }

        Status = AiLeaseStatus.Suspended;
        SuspendedAtUtc = now;
        ExpiresAtUtc = now;
        Version++;
    }

    /// <summary>
    /// Bring a suspended sandbox back. Waking it is work done on the caller's behalf, so it is also
    /// fresh activity: a resume that did not reset the idle clock would be re-parked mid-turn.
    /// </summary>
    public void Resume(DateTime now, TimeSpan lifetime, TimeSpan idleGrace)
    {
        if (Status is not AiLeaseStatus.Suspended)
        {
            throw new InvalidOperationException($"Only a suspended lease resumes, not {Status}.");
        }

        Status = AiLeaseStatus.Active;
        ExpiresAtUtc = now.Add(lifetime);
        LastRenewedAtUtc = now;
        SuspendedAtUtc = null;
        MarkActivity(now, idleGrace);
        Version++;
    }

    /// <summary>The reaper found it past expiry. Keeps the sandbox id so it can still be killed.</summary>
    public void Expire(DateTime now)
    {
        if (Status is AiLeaseStatus.Released)
        {
            return;
        }

        Status = AiLeaseStatus.Expired;
        ExpiresAtUtc = now;
        Version++;
    }

    /// <summary>
    /// Record what the execution hop needs: the credential (already encrypted by the caller) and the
    /// sandbox's agent version. Rejected once released — a dead lease must not accept credentials.
    /// </summary>
    public void SetExecutionCredential(string? ciphertext, string? envdVersion)
    {
        if (Status is AiLeaseStatus.Released)
        {
            throw new InvalidOperationException("A released lease cannot take an execution credential.");
        }

        ProtectedEnvdToken = ciphertext;
        EnvdVersion = envdVersion;
        Version++;
    }

    /// <summary>Mark that a command ran, which is what keeps the lease worth renewing.</summary>
    public void Touch(DateTime now, TimeSpan idleGrace)
    {
        if (Status is AiLeaseStatus.Released)
        {
            return;
        }

        MarkActivity(now, idleGrace);
        Version++;
    }

    /// <summary>The one place activity is stamped: the idle clock and its deadline move together.</summary>
    private void MarkActivity(DateTime now, TimeSpan idleGrace)
    {
        LastActivityAtUtc = now;
        SuspendDueAtUtc = now.Add(idleGrace);
    }

    /// <summary>True when the vendor will already have reclaimed it.</summary>
    public bool IsPastExpiry(DateTime now) => now > ExpiresAtUtc;
}