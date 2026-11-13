using System.Net;
using System.Text;
using System.Text.Json;
using AGUI.Abstractions;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Localization;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FSH.Modules.Ai.Services.Agent;

/// <summary>
/// Persists the agent session on the conversation aggregate. The AG-UI thread id IS the conversation
/// id, so there is no second session table.
///
/// Identity is (conversation id, partition key): the host adds an "isolation" partition carrying our
/// tenant+user key, and a lookup whose partitions differ is refused rather than served. Fingerprint
/// and endpoint hash are compared before deserializing, because reusing a session against a changed
/// agent configuration produces an invalid context.
/// </summary>
// MAAI001: AgentSessionStore and AgentSessionStoreKey are experimental. The suppression is scoped to
// this type because a method-level pragma cannot cover a base-class list.
#pragma warning disable MAAI001
internal sealed class AiAgentSessionStore(
    IServiceScopeFactory scopeFactory,
    IMultiTenantContextAccessor<AppTenantInfo> tenantAccessor,
    AiAgentSessionContext sessionContext) : AgentSessionStore
{
    // The AG-UI resume path puts InterruptResponseContent into the session; MAF's default polymorphic
    // AIContent resolver does not know that type, so saving would throw mid-stream without this.
    private static readonly JsonSerializerOptions SessionJson = CreateSessionJson();

    private readonly AppTenantInfo? _tenant = tenantAccessor.MultiTenantContext?.TenantInfo;

    public override async ValueTask<AgentSession?> GetSessionAsync(
        AIAgent agent,
        AgentSessionStoreKey key,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(key);

        Guid conversationId = ParseConversationId(key);
        string partitionKey = AiAgentSessionKeys.Canonicalize(key.Partitions);

        using IServiceScope scope = scopeFactory.CreateScope();
        AiDbContext db = CreateTenantScopedContext(scope);

        AiConversation? conversation = await db.AiConversations
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw NotFound(conversationId);

        // A row with no session yet is the first run of a conversation: let the host create one.
        if (conversation.SessionState is null)
        {
            return null;
        }

        GuardIdentity(conversation, partitionKey);

        return await agent.DeserializeSessionAsync(
            JsonDocument.Parse(conversation.SessionState).RootElement,
            SessionJson,
            cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask SaveSessionAsync(
        AIAgent agent,
        AgentSessionStoreKey key,
        AgentSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(agent);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(session);

        Guid conversationId = ParseConversationId(key);
        string partitionKey = AiAgentSessionKeys.Canonicalize(key.Partitions);

        using IServiceScope scope = scopeFactory.CreateScope();
        AiDbContext db = CreateTenantScopedContext(scope);

        AiConversation conversation = await db.AiConversations
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw NotFound(conversationId);

        // Never overwrite another caller's session, even if the host reaches Save directly.
        if (conversation.SessionState is not null && !AiAgentSessionKeys.Matches(conversation.SessionPartitionKey, partitionKey))
        {
            throw new CustomException(
                "This conversation's agent session belongs to a different caller.",
                (IEnumerable<string>?)null,
                HttpStatusCode.Forbidden)
                .Localized<AiResources>("Ai.SessionPartitionMismatch");
        }

        JsonElement serialized = await agent.SerializeSessionAsync(session, SessionJson, cancellationToken)
            .ConfigureAwait(false);

        // The factory populates these while selecting the agent. Saving without them would store a
        // session that no later request can validate, so refuse rather than write blanks.
        string fingerprint = sessionContext.Fingerprint
            ?? throw new InvalidOperationException("The agent fingerprint must be resolved before saving a session.");
        string endpointHash = sessionContext.EndpointHash
            ?? throw new InvalidOperationException("The provider endpoint hash must be resolved before saving a session.");

        conversation.AttachSession(
            Encoding.UTF8.GetBytes(serialized.GetRawText()),
            partitionKey,
            fingerprint,
            endpointHash);

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask DeleteSessionAsync(
        AIAgent agent,
        AgentSessionStoreKey key,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);

        Guid conversationId = ParseConversationId(key);
        string partitionKey = AiAgentSessionKeys.Canonicalize(key.Partitions);

        using IServiceScope scope = scopeFactory.CreateScope();
        AiDbContext db = CreateTenantScopedContext(scope);

        AiConversation? conversation = await db.AiConversations
            .FirstOrDefaultAsync(c => c.Id == conversationId, cancellationToken)
            .ConfigureAwait(false);

        // Missing session is a no-op. Clearing agent state must not delete the transcript.
        if (conversation is null || conversation.SessionState is null)
        {
            return;
        }

        // Same guard as Get and Save: a different partition must not be able to destroy this
        // caller's session (which would discard a pending approval).
        if (!AiAgentSessionKeys.Matches(conversation.SessionPartitionKey, partitionKey))
        {
            throw new CustomException(
                "This conversation's agent session belongs to a different caller.",
                (IEnumerable<string>?)null,
                HttpStatusCode.Forbidden)
                .Localized<AiResources>("Ai.SessionPartitionMismatch");
        }

        conversation.ClearSession();
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    private AiDbContext CreateTenantScopedContext(IServiceScope scope)
    {
        AppTenantInfo tenant = _tenant
            ?? throw new CustomException(
                "A tenant is required to run the AI agent.",
                (IEnumerable<string>?)null,
                HttpStatusCode.Unauthorized)
                .Localized<AiResources>("Ai.TenantRequired");

        // Order matters: BaseDbContext picks the connection string from the ambient tenant when the
        // context is constructed, and each tenant has its own database. Setting it after resolving
        // the context would silently write to the wrong database.
        scope.ServiceProvider.GetRequiredService<IMultiTenantContextSetter>()
            .MultiTenantContext = new MultiTenantContext<AppTenantInfo>(tenant);

        return scope.ServiceProvider.GetRequiredService<AiDbContext>();
    }

    private void GuardIdentity(AiConversation conversation, string partitionKey)
    {
        if (!AiAgentSessionKeys.Matches(conversation.SessionPartitionKey, partitionKey))
        {
            throw new CustomException(
                "This conversation's agent session belongs to a different caller.",
                (IEnumerable<string>?)null,
                HttpStatusCode.Forbidden)
                .Localized<AiResources>("Ai.SessionPartitionMismatch");
        }

        if (sessionContext.Fingerprint is not null
            && !string.Equals(conversation.AgentFingerprint, sessionContext.Fingerprint, StringComparison.Ordinal))
        {
            throw new CustomException(
                "This conversation's agent configuration has changed.",
                (IEnumerable<string>?)null,
                HttpStatusCode.Conflict)
                .Localized<AiResources>("Ai.SessionFingerprintMismatch");
        }

        if (sessionContext.EndpointHash is not null
            && !string.Equals(conversation.ProviderEndpointHash, sessionContext.EndpointHash, StringComparison.Ordinal))
        {
            throw new CustomException(
                "This conversation's model provider has changed.",
                (IEnumerable<string>?)null,
                HttpStatusCode.Conflict)
                .Localized<AiResources>("Ai.SessionProviderChanged");
        }
    }

    private static Guid ParseConversationId(AgentSessionStoreKey key) =>
        Guid.TryParse(key.SessionId, out Guid id) && id != Guid.Empty
            ? id
            : throw new NotFoundException($"AI conversation {key.SessionId} not found.")
                .Localized<AiResources>("Ai.ConversationNotFound", key.SessionId);

    private static CustomException NotFound(Guid id) =>
        new NotFoundException($"AI conversation {id} not found.")
            .Localized<AiResources>("Ai.ConversationNotFound", id);

    private static JsonSerializerOptions CreateSessionJson()
    {
        JsonSerializerOptions options = new();
        AGUIJsonUtilities.RegisterInterruptContentTypes(options);
        return options;
    }
}
#pragma warning restore MAAI001