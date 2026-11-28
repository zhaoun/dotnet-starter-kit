namespace FSH.Modules.Ai.Services.Sandboxes.Monitoring;

public sealed record AiSandboxProviderInstance(
    string InstanceId,
    string? Template,
    string Status,
    DateTime? CreatedAtUtc,
    DateTime? ExpiresAtUtc);

public interface IAiSandboxInventory
{
    Task<IReadOnlyList<AiSandboxProviderInstance>> ListAsync(CancellationToken cancellationToken = default);
}
