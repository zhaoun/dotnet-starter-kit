using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Localization;
using Microsoft.Agents.AI.Hosting;

namespace FSH.Modules.Ai.Services.Agent;

/// <summary>
/// The isolation partition the AG-UI host adds to every session key. Tenant AND user, because the
/// built-in claims-based provider only reads the user id — that would let one user id share a
/// partition across two tenants while the database layer keeps them apart.
///
/// Fail-closed: a missing tenant or user is an error, never a blank key the host would accept.
/// </summary>
internal sealed class AiAgentIsolationKeyProvider(ICurrentUser currentUser) : AgentIsolationKeyProvider
{
    public override ValueTask<string?> GetIsolationKeyAsync(CancellationToken cancellationToken = default)
    {
        string? tenantId = currentUser.GetTenant();
        Guid userId = currentUser.GetUserId();

        if (string.IsNullOrWhiteSpace(tenantId) || userId == Guid.Empty)
        {
            throw new CustomException(
                "A tenant and an authenticated user are required to run the AI agent.",
                (IEnumerable<string>?)null,
                System.Net.HttpStatusCode.Unauthorized)
                .Localized<AiResources>("Ai.TenantRequired");
        }

        return ValueTask.FromResult<string?>($"{tenantId}:{userId}");
    }
}