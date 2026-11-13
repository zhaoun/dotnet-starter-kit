namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// A tenant's model access configuration plus the full platform catalog to choose from.
/// <see cref="IsInherited"/> is true when the tenant has no saved row and therefore inherits every
/// configured platform model; <see cref="AllowedModels"/> then lists that inherited set. An empty
/// <see cref="AllowedModels"/> with <see cref="IsInherited"/> false means AI is disabled for the tenant.
/// </summary>
public sealed record AiTenantModelsDto(
    IReadOnlyList<string> AllowedModels,
    string? DefaultModel,
    bool IsInherited,
    IReadOnlyList<AiModelCatalogItemDto> Catalog);