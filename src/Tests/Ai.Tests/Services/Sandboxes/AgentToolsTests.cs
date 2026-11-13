using Ai.Tests.Support;
using FSH.Framework.Core.Context;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Services;
using FSH.Modules.Ai.Services.Agent;
using FSH.Modules.Ai.Services.Agent.Tools;
using FSH.Modules.Ai.Services.Sandboxes;
using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using FSH.Modules.Identity.Contracts.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Services.Sandboxes;

/// <summary>
/// The tools now run in a leased sandbox that outlives the call. These pin the two properties that
/// makes worth: a second call reuses the same sandbox, and every call is metered and marks the lease
/// as still in use — which is what the renewal job reads.
/// </summary>
public sealed class AgentToolsTests
{
    private readonly AiTestHarness _harness = new();

    [Fact]
    public void Create_should_return_the_three_tools_with_write_file_gated()
    {
        // write_file is the one that produces a durable artifact, so it is the one a human must approve.
        using AiDbContext db = _harness.CreateContext();
        AgentTools tools = BuildTools(db, Settings());

        IReadOnlyList<AITool> created = tools.Create();

        created.Select(t => t.Name).ShouldBe(["read_file", "execute_script", "write_file"]);
        created[0].ShouldNotBeOfType<ApprovalRequiredAIFunction>();
        created[1].ShouldNotBeOfType<ApprovalRequiredAIFunction>();
        created[2].ShouldBeOfType<ApprovalRequiredAIFunction>();
    }

    [Fact]
    public async Task A_Sandbox_Outage_Should_Degrade_To_A_Reportable_Message()
    {
        // A tool failure must not tear down a turn the caller already paid for; the model should see
        // the problem and answer for it. This is what keeps the run alive when the sandbox is down.
        await using AiDbContext db = _harness.CreateContext();
        AiOptions options = Settings();
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(db, options, context, unreachable: true);

        AIFunction function = (AIFunction)tools.Create()[1];
        AIFunctionArguments args = new() { ["script"] = "echo hi", ["language"] = "bash" };
        string result = (await function.InvokeAsync(args, CancellationToken.None))?.ToString() ?? string.Empty;

        result.ShouldStartWith("Sandbox unavailable");
    }

    [Fact]
    public async Task Two_Calls_In_One_Conversation_Should_Share_One_Sandbox()
    {
        // The whole point of the lease: a second turn must not pay for a second sandbox.
        await using AiDbContext db = _harness.CreateContext();
        AiOptions options = Settings();
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        FakeLifecycle lifecycle = new();
        AgentTools tools = BuildTools(db, options, context, lifecycle: lifecycle);

        AIFunction function = (AIFunction)tools.Create()[1];
        AIFunctionArguments args = new() { ["script"] = "echo hi", ["language"] = "bash" };
        await function.InvokeAsync(args, CancellationToken.None);
        await function.InvokeAsync(args, CancellationToken.None);

        List<AiSandboxLease> leases = await db.AiSandboxLeases.AsNoTracking().ToListAsync();
        leases.Count.ShouldBe(1);

        // Only one sandbox was ever created: the second call reused the lease.
        lifecycle.Started.ShouldBe(1);

        // Both calls are metered, and the lease is marked in use so renewal keeps it alive.
        (await db.AiSandboxInvocations.AsNoTracking().CountAsync()).ShouldBe(2);
        List<AiSandboxLease> now = await db.AiSandboxLeases.AsNoTracking().ToListAsync();
        now.Single().LastActivityAtUtc.ShouldNotBeNull();
    }

    [Fact]
    public async Task A_Command_Timeout_Should_Report_A_Timeout_Not_An_Outage()
    {
        // The sandbox is fine; the script ran long. The model must be able to tell the two apart,
        // and the run must still be metered.
        await using AiDbContext db = _harness.CreateContext();
        AiOptions options = Settings(commandTimeoutSeconds: 1);
        AiAgentSessionContext context = new() { ConversationId = Guid.CreateVersion7() };
        AgentTools tools = BuildTools(db, options, context, http: new HangingExecutionFactory());

        AIFunction function = (AIFunction)tools.Create()[1];
        AIFunctionArguments args = new() { ["script"] = "sleep 30", ["language"] = "bash" };
        string result = (await function.InvokeAsync(args, CancellationToken.None))?.ToString() ?? string.Empty;

        result.ShouldStartWith("Command timed out");
        (await db.AiSandboxInvocations.AsNoTracking().CountAsync()).ShouldBe(1);
    }

    private static AiOptions Settings(int commandTimeoutSeconds = 120) => new()
    {
        Sandbox = new AiSandboxOptions
        {
            Backend = AiSandboxOptions.AgsxBackend,
            Domain = "sandbox.test",
            ApiKey = "sbx-test",
            Template = "base",
            CommandTimeoutSeconds = commandTimeoutSeconds,
            SandboxTimeoutSeconds = 300,
            IdleGraceSeconds = 900,
        },
    };

    private static AgentTools BuildTools(
        AiDbContext db, AiOptions options, AiAgentSessionContext? context = null,
        IHttpClientFactory? http = null, bool unreachable = false, FakeLifecycle? lifecycle = null)
    {
        IHttpClientFactory factory = http
            ?? (unreachable ? new UnansweredFactory() : new StubFactory());
        AiSandboxClient client = new(Options.Create(options), factory);
        AiSandboxLeaseStore leases = new(
            db,
            lifecycle ?? new FakeLifecycle(),
            new AiSecretProtector(new EphemeralDataProtectionProvider()),
            Options.Create(options),
            NullLogger<AiSandboxLeaseStore>.Instance);

        return new AgentTools(
            leases,
            context ?? new AiAgentSessionContext { ConversationId = Guid.CreateVersion7() },
            client,
            Substitute.For<Mediator.IMediator>(),
            Substitute.For<IUserService>(),
            Substitute.For<ICurrentUser>(),
            Options.Create(options),
            NullLogger<AgentTools>.Instance);
    }

    /// <summary>Hands out a valid sandbox so the tools can be tested without a vendor.</summary>
    private sealed class StubFactory : IHttpClientFactory
    {
        public int Creates { get; private set; }

#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public System.Net.Http.HttpClient CreateClient(string name) => new(new StubHandler(this), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class StubHandler(StubFactory owner) : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
            {
                // Only the control-plane create counts; the execution hop posts too.
                if (request.Method == System.Net.Http.HttpMethod.Post
                    && request.RequestUri!.AbsolutePath == "/sandboxes")
                {
                    owner.Creates++;
                }

                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Created)
                {
                    Content = new System.Net.Http.StringContent(
                        """
                        {"sandboxID":"sbx-stub-1","domain":"sandbox.test","envdAccessToken":"sit-1","envdVersion":"0.2.10","alias":"base"}
                        """,
                        System.Text.Encoding.UTF8,
                        "application/json"),
                });
            }
        }
    }

    /// <summary>Never answers, so the tools must degrade rather than tear the turn down.</summary>
    private sealed class UnansweredFactory : IHttpClientFactory
    {
#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public System.Net.Http.HttpClient CreateClient(string name) =>
            new(new UnansweredHandler(), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class UnansweredHandler : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
                throw new System.Net.Http.HttpRequestException("no route to host");
        }
    }

    /// <summary>Control plane answers; the execution hop never produces a byte — the timeout path.</summary>
    private sealed class HangingExecutionFactory : IHttpClientFactory
    {
#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public System.Net.Http.HttpClient CreateClient(string name) => new(new Handler(), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class Handler : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (request.RequestUri!.AbsolutePath.Contains("/process.Process/Start", StringComparison.Ordinal))
                {
                    return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                    {
                        Content = new System.Net.Http.StreamContent(new HangingStream()),
                    });
                }

                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Created)
                {
                    Content = new System.Net.Http.StringContent(
                        """
                        {"sandboxID":"sbx-stub-1","domain":"sandbox.test","envdAccessToken":"sit-1","envdVersion":"0.2.10","alias":"base"}
                        """,
                        System.Text.Encoding.UTF8,
                        "application/json"),
                });
            }
        }
    }

    private sealed class FakeLifecycle : IAiSandboxLifecycle
    {
        public int Started { get; private set; }

        public Task<AiSandboxHandle> StartAsync(
            string templateName, TimeSpan lifetime, CancellationToken cancellationToken = default)
        {
            Started++;
            return Task.FromResult(new AiSandboxHandle($"sbx-{Started}", "sandbox.test", DateTimeOffset.UtcNow.Add(lifetime), "sit-1", "0.2.10"));
        }

        public Task RenewAsync(
            string instanceId, TimeSpan lifetime, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task ReleaseAsync(string instanceId, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<AiSandboxQuota> DescribeQuotaAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiSandboxQuota(null, null, null, null));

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
}