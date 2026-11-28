namespace FSH.Modules.Ai.Contracts.Dtos;

public sealed record AiSandboxQuotaDto(
    long? MaxConcurrentInstances,
    long? MaxPausedInstances,
    long? InUse,
    long? PausedInUse);

public sealed record AiSandboxMonitoringCountsDto(
    int Total,
    int Running,
    int Paused,
    int Failed,
    int VendorOnly,
    int LeaseOnly,
    int Unknown);

public sealed record AiSandboxJobStatusDto(
    string Name,
    string State,
    DateTime? LastStartedAtUtc,
    DateTime? LastSucceededAtUtc,
    DateTime? LastFailedAtUtc,
    string? LastError);

public sealed record AiSandboxMonitoringDto(
    bool Configured,
    string? Backend,
    string? Domain,
    string? ApiUrl,
    string? Template,
    string ControlPlaneState,
    string InventorySupport,
    AiSandboxQuotaDto Quota,
    AiSandboxMonitoringCountsDto Counts,
    IReadOnlyList<AiSandboxJobStatusDto> Jobs,
    IReadOnlyList<string> PartialErrors,
    DateTime? ObservedAtUtc,
    bool Stale);

public sealed record AiSandboxInstanceDto(
    string InstanceId,
    string? TenantId,
    Guid? ConversationId,
    Guid? LeaseId,
    string Backend,
    string? Template,
    string ProviderStatus,
    string LeaseStatus,
    string ReconciliationStatus,
    DateTime? CreatedAtUtc,
    DateTime? ExpiresAtUtc,
    DateTime? LastActivityAtUtc,
    int InvocationCount,
    int SucceededCount,
    int FailedCount,
    long P95DurationMs,
    long ArtifactBytes);
