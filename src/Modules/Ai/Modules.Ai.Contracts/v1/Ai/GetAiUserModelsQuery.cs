using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Reads a user's model access configuration and the tenant's effective catalog. Tenant-admin surface:
/// the user must belong to the current tenant.
/// </summary>
public sealed record GetAiUserModelsQuery(Guid UserId) : IQuery<AiUserModelsDto>;