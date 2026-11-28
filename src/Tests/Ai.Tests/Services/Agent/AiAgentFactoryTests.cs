using Ai.Tests.Spikes;
using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services;
using FSH.Modules.Ai.Services.Agent;
using FSH.Modules.Ai.Services.Agent.Tools;
using FSH.Modules.Ai.Services.Agent.Extensions;
using FSH.Modules.Ai.Services.Sandboxes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Services.Agent;

public sealed class AiAgentFactoryTests
{
    private const string ModelId = "test-model";
    private const string OtherModelId = "other-model";
    private const string Endpoint = "https://provider.test/v1";

    private readonly AiTestHarness _harness = new();
    private readonly ICurrentUser _currentUser = Substitute.For<ICurrentUser>();
    private readonly IChatClient _fakeClient = Substitute.For<IChatClient>();
    private readonly Guid _userId = Guid.CreateVersion7();

    public AiAgentFactoryTests()
    {
        _currentUser.GetUserId().Returns(_userId);
        _currentUser.GetTenant().Returns(AiTestHarness.TenantA);
    }

    [Fact]
    public async Task CreateAsync_Should_Produce_A_Stable_Fingerprint_For_The_Same_Configuration()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        AiAgentSessionContext first = new() { ConversationId = id };
        AiAgentSessionContext second = new() { ConversationId = id };

        await Build(db, first).CreateAsync(await LoadAsync(db, id), null, CancellationToken.None);
        await Build(db, second).CreateAsync(await LoadAsync(db, id), null, CancellationToken.None);

        first.Fingerprint.ShouldNotBeNullOrWhiteSpace();
        first.Fingerprint.ShouldBe(second.Fingerprint);
        first.EndpointHash.ShouldBe(second.EndpointHash);
        first.ModelId.ShouldBe(ModelId);
    }

    [Fact]
    public async Task CreateAsync_Should_Ignore_Extension_State_When_No_Sandbox_Is_Configured()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        AiAgentSessionContext baseline = new() { ConversationId = id };
        AiAgentSessionContext changed = new() { ConversationId = id };

        // Act
        await Build(db, baseline).CreateAsync(await LoadAsync(db, id), null, CancellationToken.None);
        db.AiExtensionStates.Add(AiExtensionState.Create("word", false, DateTime.UtcNow));
        await db.SaveChangesAsync(CancellationToken.None);
        await Build(db, changed).CreateAsync(await LoadAsync(db, id), null, CancellationToken.None);

        // Assert
        baseline.Fingerprint.ShouldNotBeNullOrWhiteSpace();
        changed.Fingerprint.ShouldBe(baseline.Fingerprint);
    }

    [Fact]
    public async Task CreateAsync_Should_Include_The_Enabled_Extension_Fingerprint_In_The_Agent_Fingerprint()
    {
        // Arrange
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        AiAgentSessionContext baseline = new() { ConversationId = id };
        AiAgentSessionContext disabled = new() { ConversationId = id };
        AiAgentSessionContext reenabled = new() { ConversationId = id };

        // Act
        await Build(db, baseline, configureSandbox: true)
            .CreateAsync(await LoadAsync(db, id), null, CancellationToken.None);
        AiExtensionState state = AiExtensionState.Create("word", false, DateTime.UtcNow);
        db.AiExtensionStates.Add(state);
        await db.SaveChangesAsync(CancellationToken.None);
        await Build(db, disabled, configureSandbox: true)
            .CreateAsync(await LoadAsync(db, id), null, CancellationToken.None);
        state.SetEnabled(true, DateTime.UtcNow);
        await db.SaveChangesAsync(CancellationToken.None);
        await Build(db, reenabled, configureSandbox: true)
            .CreateAsync(await LoadAsync(db, id), null, CancellationToken.None);

        // Assert
        baseline.Fingerprint.ShouldNotBeNullOrWhiteSpace();
        disabled.Fingerprint.ShouldNotBe(baseline.Fingerprint);
        disabled.EndpointHash.ShouldBe(baseline.EndpointHash);
        disabled.ModelId.ShouldBe(baseline.ModelId);
        reenabled.Fingerprint.ShouldBe(baseline.Fingerprint);
    }

    [Fact]
    public async Task CreateAsync_Should_Change_The_Fingerprint_When_The_Model_Changes()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        AiAgentSessionContext baseline = new() { ConversationId = id };
        AiAgentSessionContext changed = new() { ConversationId = id };

        await Build(db, baseline).CreateAsync(await LoadAsync(db, id), null, CancellationToken.None);
        await Build(db, changed).CreateAsync(await LoadAsync(db, id), OtherModelId, CancellationToken.None);

        changed.Fingerprint.ShouldNotBe(baseline.Fingerprint);
    }

    [Fact]
    public async Task CreateAsync_Should_Change_The_Fingerprint_When_The_Instructions_Change()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        AiAgentSessionContext baseline = new() { ConversationId = id };
        AiAgentSessionContext changed = new() { ConversationId = id };

        await Build(db, baseline).CreateAsync(await LoadAsync(db, id), null, CancellationToken.None);
        await Build(db, changed, instructions: "be terse").CreateAsync(await LoadAsync(db, id), null, CancellationToken.None);

        changed.Fingerprint.ShouldNotBe(baseline.Fingerprint);
    }

    [Fact]
    public async Task CreateAsync_Should_Pin_The_Requested_Model_On_The_Conversation()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);

        await Build(db, new AiAgentSessionContext { ConversationId = id })
            .CreateAsync(await LoadAsync(db, id), OtherModelId, CancellationToken.None);

        db.ChangeTracker.Clear();
        AiConversation? conversation = await db.AiConversations.FindAsync(id);
        conversation!.ModelId.ShouldBe(OtherModelId);
    }

    [Fact]
    public async Task CreateAsync_Should_Throw_Forbidden_For_A_Model_The_Caller_May_Not_Use()
    {
        await using AiDbContext db = _harness.CreateContext();
        Guid id = await SeedAsync(db);
        db.AiUserModelAccess.Add(AiUserModelAccess.Create(_userId, [ModelId]));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        CustomException ex = await Should.ThrowAsync<CustomException>(async () =>
            await Build(db, new AiAgentSessionContext { ConversationId = id })
                .CreateAsync(await LoadAsync(db, id), OtherModelId, CancellationToken.None));

        ex.StatusCode.ShouldBe(System.Net.HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task CreateAsync_Should_Expose_Unwrapped_Durable_Tools_When_The_Conversation_AutoApproves()
    {
        await using AiDbContext db = _harness.CreateContext();
        AiConversation conversation = AiConversation.Create(
            "t", _userId, approvalMode: FSH.Modules.Ai.Contracts.Dtos.AiApprovalMode.AutoApprove);
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync(CancellationToken.None);
        db.ChangeTracker.Clear();
        using ScriptedChatClient client = new("write_file", "call-1", "a.txt", toolIterations: 0);
        AiAgentSessionContext context = new() { ConversationId = conversation.Id };

        AIAgent agent = await Build(db, context, configureSandbox: true, chatClient: client)
            .CreateAsync(await LoadAsync(db, conversation.Id), null, CancellationToken.None);
        await agent.RunAsync("hello", cancellationToken: CancellationToken.None);

        ChatOptions? chatOptions = client.LastOptions.ShouldNotBeNull();
        IList<AITool> tools = chatOptions.Tools ?? throw new InvalidOperationException("tools missing");
        AITool write = tools.Single(x => x.Name == AgentTools.WriteFileName);
        AITool save = tools.Single(x => x.Name == AgentTools.SaveArtifactName);
        write.ShouldNotBeOfType<ApprovalRequiredAIFunction>();
        save.ShouldNotBeOfType<ApprovalRequiredAIFunction>();
    }

    private AiAgentFactory Build(
        AiDbContext db, AiAgentSessionContext context, string? instructions = null, bool configureSandbox = false,
        IChatClient? chatClient = null)
    {
        AiOptions options = Settings(instructions, configureSandbox);
        var protector = new AiSecretProtector(new EphemeralDataProtectionProvider());
        var clientFactory = new AiChatClientFactory(
            Options.Create(options), protector, Substitute.For<ILogger<AiChatClientFactory>>(), _ => chatClient ?? _fakeClient);
        var transcriptWriter = new AiTranscriptWriter(db, Microsoft.Extensions.Logging.Abstractions.NullLogger<AiTranscriptWriter>.Instance);

        // No sandbox is configured here, which is the gate's "no file tools" state: the factory must
        // still build an agent, just without them.
        IHttpClientFactory httpFactory = new SingleUseHttpClientFactory();
        AiSandboxClient sandboxClient = new(Options.Create(options), httpFactory);
#pragma warning disable CA2000 // The lease store is never invoked: the gate returns no file tools here.
        var leaseStore = new FSH.Modules.Ai.Services.Sandboxes.AiSandboxLeaseStore(
            db,
            new StubLifecycle(),
            new AiSecretProtector(new EphemeralDataProtectionProvider()),
            Options.Create(options),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<FSH.Modules.Ai.Services.Sandboxes.AiSandboxLeaseStore>.Instance);
        AgentTools agentTools = new(
            leaseStore,
            context,
            sandboxClient,
            httpFactory,
            Substitute.For<Mediator.IMediator>(),
            Substitute.For<FSH.Modules.Identity.Contracts.Services.IUserService>(),
            _currentUser,
            Options.Create(options),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentTools>.Instance);
#pragma warning restore CA2000
        var extensionCatalog = new AiExtensionCatalog(
            Options.Create(options), Microsoft.Extensions.Logging.Abstractions.NullLogger<AiExtensionCatalog>.Instance);
        var extensionRuntime = new AiExtensionRuntime(db, extensionCatalog);

        return new AiAgentFactory(
            clientFactory,
            new AiModelAccessService(db, _currentUser, Options.Create(options)),
            Options.Create(options),
            context,
            new AiChatHistoryProvider(db, Options.Create(options), context, transcriptWriter),
            _currentUser,
            transcriptWriter,
            sandboxClient,
            agentTools,
            new FSH.Modules.Ai.Services.RuntimeSettings.AiOptionsRuntimeSettingsProvider(Options.Create(options)),
            db,
            extensionRuntime);
    }

    private sealed class StubLifecycle : FSH.Modules.Ai.Services.Sandboxes.Lifecycle.IAiSandboxLifecycle
    {
        public Task<FSH.Modules.Ai.Services.Sandboxes.Lifecycle.AiSandboxHandle> StartAsync(
            string templateName, TimeSpan lifetime, string clientToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(new FSH.Modules.Ai.Services.Sandboxes.Lifecycle.AiSandboxHandle("sbx", "sandbox.test", DateTimeOffset.UtcNow.Add(lifetime), "sit-1", "0.2.10"));

        public Task RenewAsync(string instanceId, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ReleaseAsync(string instanceId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<FSH.Modules.Ai.Services.Sandboxes.Lifecycle.AiSandboxQuota> DescribeQuotaAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new FSH.Modules.Ai.Services.Sandboxes.Lifecycle.AiSandboxQuota(null, null, null, null));

        public int Suspended { get; private set; }

        public int Resumed { get; private set; }

        public Task SuspendAsync(string instanceId, CancellationToken cancellationToken = default)
        {
            Suspended++;
            return Task.CompletedTask;
        }

        public Task ResumeAsync(string instanceId, CancellationToken cancellationToken = default)
        {
            Resumed++;
            return Task.CompletedTask;
        }
    }

    private sealed class SingleUseHttpClientFactory : System.Net.Http.IHttpClientFactory
    {
        public System.Net.Http.HttpClient CreateClient(string name) => new();
    }

    private static AiOptions Settings(string? instructions, bool configureSandbox = false)
    {
        AiOptions options = new()
        {
            Instructions = instructions,
            DefaultModel = ModelId,
            Providers = { ["openai"] = new AiProviderOptions { Endpoint = Endpoint, ApiKey = "sk-test" } },
            Models =
            {
                [ModelId] = new AiModelOptions { Provider = "openai", Model = ModelId, DisplayName = "Test" },
                [OtherModelId] = new AiModelOptions { Provider = "openai", Model = OtherModelId, DisplayName = "Other" },
            },
        };
        if (configureSandbox)
        {
            options.Sandbox = new AiSandboxOptions
            {
                Backend = AiSandboxOptions.AgsxBackend,
                Domain = "sandbox.test",
                ApiKey = "sbx-test",
                Template = "base",
            };
        }

        return options;
    }

    private async Task<Guid> SeedAsync(AiDbContext db)
    {
        var conversation = AiConversation.Create("t", _userId);
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return conversation.Id;
    }

    private static async Task<AiConversation> LoadAsync(AiDbContext db, Guid id) =>
        await db.AiConversations.FindAsync(id) ?? throw new InvalidOperationException("seed missing");
}