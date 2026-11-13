using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Upserts the current tenant's allowed model set and default model. <paramref name="AllowedModels"/>
/// must be a subset of the platform catalog; an empty array disables AI for the tenant.
/// <paramref name="DefaultModel"/> must be null or a member of <paramref name="AllowedModels"/>.
/// </summary>
public sealed record UpdateAiTenantModelsCommand(
    string[] AllowedModels,
    string? DefaultModel = null) : ICommand<AiTenantModelsDto>;