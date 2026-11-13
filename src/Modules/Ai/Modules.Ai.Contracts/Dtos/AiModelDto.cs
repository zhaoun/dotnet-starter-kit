namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// One model in the read-only catalog returned to a tenant. Carries only what a client needs to pick a
/// model: the stable <see cref="Id"/> a conversation pins, a human-facing name, declared capabilities,
/// and whether it is the current tenant's effective default. Deliberately omits the provider endpoint,
/// the API key and the vendor model string — none of those leave the server.
/// </summary>
public sealed record AiModelDto(
    string Id,
    string DisplayName,
    IReadOnlyList<string> Capabilities,
    bool IsDefault);