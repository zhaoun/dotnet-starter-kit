namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// A user's model access configuration plus the tenant's effective catalog to choose from.
/// <see cref="IsInherited"/> is true when the user has no saved row and therefore inherits the
/// tenant's allowed set; <see cref="AllowedModels"/> then lists that inherited set. An empty
/// <see cref="AllowedModels"/> with <see cref="IsInherited"/> false means AI is disabled for the user.
/// </summary>
public sealed record AiUserModelsDto(
    IReadOnlyList<string> AllowedModels,
    bool IsInherited,
    IReadOnlyList<AiModelCatalogItemDto> Catalog);