namespace FSH.Modules.Ai.Services;

/// <summary>
/// The effective model access for one user in one tenant: the catalog ids they may use, and the
/// default to ride when nothing is pinned. <see cref="DefaultModelId"/> is null when no usable
/// default exists — the caller decides whether that is a 503.
/// </summary>
public sealed record AiModelAccess(IReadOnlySet<string> AllowedModelIds, string? DefaultModelId);