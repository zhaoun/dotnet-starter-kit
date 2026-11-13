namespace FSH.Modules.Ai.Contracts.Dtos;

/// <summary>
/// One platform catalog model as shown to an operator configuring access. <see cref="IsConfigured"/>
/// is false when the model's provider lacks an endpoint or key — selectable in the catalog, but it
/// cannot serve a turn until configured. Never carries the provider endpoint, key or vendor string.
/// </summary>
public sealed record AiModelCatalogItemDto(
    string Id,
    string DisplayName,
    bool IsConfigured);