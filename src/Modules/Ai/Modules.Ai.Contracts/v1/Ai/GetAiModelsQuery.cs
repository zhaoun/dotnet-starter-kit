using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Lists the models the current user may use: platform catalog ∩ tenant access ∩ user access, keeping
/// only fully configured providers, ordered by display name. An unconfigured deployment — or a user
/// with no granted models — returns an empty list, not an error.
/// </summary>
public sealed record GetAiModelsQuery : IQuery<IReadOnlyList<AiModelDto>>;