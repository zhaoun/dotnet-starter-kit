using FSH.Modules.Ai.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Ai.Contracts.v1.Ai;

/// <summary>
/// Reads the current tenant's model access configuration and the full platform catalog. Intended for
/// the platform operator: the admin app scopes the request to the target tenant via the tenant header.
/// </summary>
public sealed record GetAiTenantModelsQuery : IQuery<AiTenantModelsDto>;