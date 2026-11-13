using Ai.Tests.Support;
using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Ai.Tests.Jobs;

public sealed class ClearStaleAgentSessionsJobTests
{
    private readonly AiTestHarness _harness = new();

    [Fact]
    public async Task RunAsync_Should_Clear_Session_Columns_But_Keep_The_Conversation_And_Transcript()
    {
        Guid id = await SeedAsync(DateTime.UtcNow.AddDays(-10), withMessage: true);

        await RunJobAsync();

        await using AiDbContext db = _harness.CreateContext();
        AiConversation conversation = await db.AiConversations.AsNoTracking().SingleAsync(c => c.Id == id);
        conversation.SessionState.ShouldBeNull();
        conversation.SessionPartitionKey.ShouldBeNull();
        conversation.AgentFingerprint.ShouldBeNull();
        conversation.ProviderEndpointHash.ShouldBeNull();
        (await db.AiMessages.CountAsync(m => m.ConversationId == id)).ShouldBe(1);
    }

    [Fact]
    public async Task RunAsync_Should_Leave_A_Recently_Used_Session_Alone()
    {
        Guid id = await SeedAsync(DateTime.UtcNow.AddDays(-1), withMessage: false);

        await RunJobAsync();

        await using AiDbContext db = _harness.CreateContext();
        AiConversation conversation = await db.AiConversations.AsNoTracking().SingleAsync(c => c.Id == id);
        conversation.SessionState.ShouldNotBeNull();
    }

    [Fact]
    public async Task RunAsync_Should_Not_Touch_A_Conversation_Without_A_Session()
    {
        Guid id = await SeedAsync(DateTime.UtcNow.AddDays(-30), withMessage: false, withSession: false);

        await RunJobAsync();

        await using AiDbContext db = _harness.CreateContext();
        (await db.AiConversations.CountAsync(c => c.Id == id)).ShouldBe(1);
    }

    private async Task<Guid> SeedAsync(DateTime updated, bool withMessage, bool withSession = true)
    {
        await using AiDbContext db = _harness.CreateContext();
        var conversation = AiConversation.Create("stale", Guid.CreateVersion7());
        if (withSession)
        {
            conversation.AttachSession([1, 2, 3], "isolation=t:u", "fp", "ep");
        }

        if (withMessage)
        {
            conversation.AddMessage(AiMessageRole.User, "hello");
        }

        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();

        // AttachSession stamps UpdatedAtUtc with "now"; backdate it so the retention window is exercised.
        AiConversation tracked = await db.AiConversations.SingleAsync(c => c.Id == conversation.Id);
        db.Entry(tracked).Property(c => c.UpdatedAtUtc).CurrentValue = updated;
        await db.SaveChangesAsync();
        return conversation.Id;
    }

    private async Task RunJobAsync()
    {
        var services = new ServiceCollection();
        _harness.AddAiServices(services);

        var tenantStore = Substitute.For<IMultiTenantStore<AppTenantInfo>>();
        tenantStore.GetAllAsync().Returns([new AppTenantInfo(AiTestHarness.TenantA, AiTestHarness.TenantA)]);
        services.AddSingleton(tenantStore);

        await using ServiceProvider provider = services.BuildServiceProvider();
        var job = new ClearStaleAgentSessionsJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Substitute.For<ILogger<ClearStaleAgentSessionsJob>>());

        await job.RunAsync(CancellationToken.None);
    }
}