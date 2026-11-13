using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Upserts a user's allowed model set. <paramref name="AllowedModels"/> must be a subset of the
/// tenant's effective allowed set; an empty array disables AI for the user. The user must belong to
/// the current tenant.
/// </summary>
public sealed record UpdateAiUserModelsCommand(
    Guid UserId,
    string[] AllowedModels) : ICommand<AiUserModelsDto>;