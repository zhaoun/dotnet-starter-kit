using Ai.Tests.Spikes;
using Ai.Tests.Support;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services.Agent;
using Finbuckle.MultiTenant.Abstractions;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Ai.Tests.Services.Agent;

// MAAI001: the store and its key type are experimental; scoped to this test class.
#pragma warning disable MAAI001
public sealed class AiAgentSessionStoreTests
{
    private readonly AiTestHarness _harness = new();

    [Fact]
    public async Task GetSessionAsync_Should_Throw_NotFound_When_The_Conversation_Is_Missing()
    {
        await using ServiceProvider provider = _harness.CreateProvider();
        AiAgentSessionStore store = CreateStore(provider);

        await Should.ThrowAsync<NotFoundException>(async () =>
            await store.GetSessionAsync(NewAgent(), Key(Guid.CreateVersion7().ToString()), CancellationToken.None));
    }

    [Fact]
    public async Task GetSessionAsync_Should_Return_Null_When_No_Session_Is_Stored_Yet()
    {
        // First run of a conversation: the host must be allowed to create a session.
        await using ServiceProvider provider = _harness.CreateProvider();
        Guid id = await SeedConversationAsync();
        AiAgentSessionStore store = CreateStore(provider);

        AgentSession? session = await store.GetSessionAsync(NewAgent(), Key(id.ToString()), CancellationToken.None);

        session.ShouldBeNull();
    }

    [Fact]
    public async Task Save_then_Get_Should_Round_Trip_The_Session()
    {
        await using ServiceProvider provider = _harness.CreateProvider();
        Guid id = await SeedConversationAsync();
        AiAgentSessionStore store = CreateStore(provider);
        AIAgent agent = NewAgent();

        AgentSession session = await agent.CreateSessionAsync();
        await store.SaveSessionAsync(agent, Key(id.ToString()), session, CancellationToken.None);

        AgentSession? restored = await store.GetSessionAsync(agent, Key(id.ToString()), CancellationToken.None);

        restored.ShouldNotBeNull();
    }

    [Fact]
    public async Task GetSessionAsync_Should_Return_Independent_Instances()
    {
        // The contract forbids handing out a cached live session.
        await using ServiceProvider provider = _harness.CreateProvider();
        Guid id = await SeedConversationAsync();
        AiAgentSessionStore store = CreateStore(provider);
        AIAgent agent = NewAgent();

        AgentSession session = await agent.CreateSessionAsync();
        await store.SaveSessionAsync(agent, Key(id.ToString()), session, CancellationToken.None);

        AgentSession? first = await store.GetSessionAsync(agent, Key(id.ToString()), CancellationToken.None);
        AgentSession? second = await store.GetSessionAsync(agent, Key(id.ToString()), CancellationToken.None);

        ReferenceEquals(first, second).ShouldBeFalse();
    }

    [Fact]
    public async Task GetSessionAsync_Should_Refuse_A_Different_Partition()
    {
        await using ServiceProvider provider = _harness.CreateProvider();
        Guid id = await SeedConversationAsync();
        AiAgentSessionStore store = CreateStore(provider);
        AIAgent agent = NewAgent();

        AgentSession session = await agent.CreateSessionAsync();
        await store.SaveSessionAsync(agent, Key(id.ToString()), session, CancellationToken.None);

        CustomException ex = await Should.ThrowAsync<CustomException>(async () =>
            await store.GetSessionAsync(agent, ForeignKey(id), CancellationToken.None));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SaveSessionAsync_Should_Not_Overwrite_Another_Callers_Session()
    {
        await using ServiceProvider provider = _harness.CreateProvider();
        Guid id = await SeedConversationAsync();
        AiAgentSessionStore store = CreateStore(provider);
        AIAgent agent = NewAgent();

        AgentSession session = await agent.CreateSessionAsync();
        await store.SaveSessionAsync(agent, Key(id.ToString()), session, CancellationToken.None);

        CustomException ex = await Should.ThrowAsync<CustomException>(async () =>
            await store.SaveSessionAsync(agent, ForeignKey(id), await agent.CreateSessionAsync(), CancellationToken.None));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GetSessionAsync_Should_Refuse_When_The_Agent_Fingerprint_Changed()
    {
        await using ServiceProvider provider = _harness.CreateProvider();
        Guid id = await SeedConversationAsync();
        AiAgentSessionContext context = new() { ConversationId = id, Fingerprint = "fp-1", EndpointHash = "ep-1" };
        AiAgentSessionStore store = CreateStore(provider, context);
        AIAgent agent = NewAgent();

        AgentSession session = await agent.CreateSessionAsync();
        await store.SaveSessionAsync(agent, Key(id.ToString()), session, CancellationToken.None);

        context.Fingerprint = "fp-2";
        CustomException ex = await Should.ThrowAsync<CustomException>(async () =>
            await store.GetSessionAsync(agent, Key(id.ToString()), CancellationToken.None));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task DeleteSessionAsync_Should_Clear_Session_Columns_But_Keep_The_Conversation()
    {
        await using ServiceProvider provider = _harness.CreateProvider();
        Guid id = await SeedConversationAsync();
        AiAgentSessionStore store = CreateStore(provider);
        AIAgent agent = NewAgent();

        AgentSession session = await agent.CreateSessionAsync();
        await store.SaveSessionAsync(agent, Key(id.ToString()), session, CancellationToken.None);
        await store.DeleteSessionAsync(agent, Key(id.ToString()), CancellationToken.None);

        await using AiDbContext db = _harness.CreateContext();
        AiConversation conversation = await db.AiConversations.AsNoTracking().SingleAsync(c => c.Id == id);
        conversation.SessionState.ShouldBeNull();
        conversation.SessionPartitionKey.ShouldBeNull();
        conversation.AgentFingerprint.ShouldBeNull();
        conversation.ProviderEndpointHash.ShouldBeNull();
    }

    [Fact]
    public async Task DeleteSessionAsync_Should_Refuse_A_Different_Partition()
    {
        // Destroying a session discards a pending approval, so Delete carries the same guard as
        // Get and Save rather than trusting the caller.
        await using ServiceProvider provider = _harness.CreateProvider();
        Guid id = await SeedConversationAsync();
        AiAgentSessionStore store = CreateStore(provider);
        AIAgent agent = NewAgent();

        AgentSession session = await agent.CreateSessionAsync();
        await store.SaveSessionAsync(agent, Key(id.ToString()), session, CancellationToken.None);

        CustomException ex = await Should.ThrowAsync<CustomException>(async () =>
            await store.DeleteSessionAsync(agent, ForeignKey(id), CancellationToken.None));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);

        await using AiDbContext db = _harness.CreateContext();
        AiConversation conversation = await db.AiConversations.AsNoTracking().SingleAsync(c => c.Id == id);
        conversation.SessionState.ShouldNotBeNull();
    }

    [Fact]
    public async Task DeleteSessionAsync_Should_Be_A_NoOp_For_A_Missing_Conversation()
    {
        await using ServiceProvider provider = _harness.CreateProvider();
        AiAgentSessionStore store = CreateStore(provider);
        Guid missing = Guid.CreateVersion7();

        await store.DeleteSessionAsync(NewAgent(), Key(missing.ToString()), CancellationToken.None);

        await using AiDbContext db = _harness.CreateContext();
        (await db.AiConversations.CountAsync(c => c.Id == missing)).ShouldBe(0);
    }

    private static AiAgentSessionStore CreateStore(ServiceProvider provider, AiAgentSessionContext? context = null) =>
        new(provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IMultiTenantContextAccessor<AppTenantInfo>>(),
            context ?? new AiAgentSessionContext { Fingerprint = "fp-1", EndpointHash = "ep-1" });

    private static AgentSessionStoreKey Key(string sessionId) =>
        new(sessionId, new Dictionary<string, string> { ["isolation"] = "tenant-alpha:user-1" });

    private static AgentSessionStoreKey ForeignKey(Guid id) =>
        new(id.ToString(), new Dictionary<string, string> { ["isolation"] = "tenant-alpha:user-2" });

#pragma warning disable CA2000 // Ownership transfers to the agent, which the test owns.
    private static HarnessAgent NewAgent()
    {
        ScriptedChatClient client = new("write_file", "call-1", "a.txt");
        return client.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "store-test",
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableOpenTelemetry = true,
        });
    }
#pragma warning restore CA2000

    private async Task<Guid> SeedConversationAsync()
    {
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("t", Guid.CreateVersion7());
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        return conversation.Id;
    }
}
#pragma warning restore MAAI001