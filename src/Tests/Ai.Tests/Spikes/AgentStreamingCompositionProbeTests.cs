using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using Ai.Tests.Support;
using FSH.Modules.Ai.Services.Agent;
using FSH.Modules.Auditing;
using FSH.Modules.Auditing.Contracts;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Hosting;
using Microsoft.Agents.AI.Hosting.AGUI.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Ai.Tests.Spikes;

// Closes the last weakly-verified acceptance item: the audit middleware buffers every response body
// EXCEPT when the request's Accept names text/event-stream. Both halves were tested separately; this
// proves the composition — real middleware in front of the real AG-UI endpoint — still streams
// incrementally. A gated model makes buffering observable: if the body were buffered, the first
// frame could not arrive before the gate opens.
#pragma warning disable MAAI001
public sealed class AgentStreamingCompositionProbeTests(ITestOutputHelper output)
{
    [Fact]
    public async Task First_event_should_arrive_before_the_model_finishes_through_the_audit_middleware()
    {
        AiTestHarness harness = new();
        TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable CA2000 // Ownership transfers to the agent, which the host owns per request.
        GatedChatClient client = new(gate);
#pragma warning restore CA2000

        var services = new ServiceCollection();
        harness.AddAiServices(services);
        services.AddSingleton(new AuditHttpOptions());
        services.AddSingleton<IAuditPublisher>(new StubAuditPublisher());
        services.AddAGUIServer();
        services.AddKeyedScoped<AgentSessionStore>("ai", (_, _) => new RecordingStore());
        services.AddScoped<AgentIsolationKeyProvider>(_ => new FixedKey("tenant-a:user-1"));

        WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        foreach (ServiceDescriptor descriptor in services)
        {
            builder.Services.Add(descriptor);
        }

        await using WebApplication app = builder.Build();
        app.UseMiddleware<AuditHttpMiddleware>();
#pragma warning disable CA2000 // Ownership transfers to the agent, which the host owns per request.
        IterationLimitSummaryChatClient summarizingClient = new(client, maxIterations: 4);
#pragma warning restore CA2000
        app.MapAGUIServer("/agent", _ => summarizingClient.AsHarnessAgent(new HarnessAgentOptions
        {
            Name = "ai",
            MaximumIterationsPerRequest = 4,
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableOpenTelemetry = true,
        }));

        await app.StartAsync();
        string address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using HttpClient http = new() { BaseAddress = new Uri(address) };

        using HttpRequestMessage request = new(HttpMethod.Post, "/agent")
        {
            Content = new StringContent(
                """{"threadId":"t-1","runId":"r-1","state":{},"tools":[],"context":[],"messages":[{"id":"m1","role":"user","content":"hi"}]}""",
                Encoding.UTF8,
                "application/json"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        using HttpResponseMessage response = await http.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        ((int)response.StatusCode).ShouldBe(200);

        await using Stream stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using StreamReader reader = new(stream);

        // The gate is still closed, so the model has not finished. A buffered body would block here.
        string? first = await ReadFirstDataLineAsync(reader, timeout.Token);
        output.WriteLine($"=== FIRST FRAME (gate closed) === {first}");
        first.ShouldNotBeNull();
        first.ShouldContain("RUN_STARTED");
        gate.Task.IsCompleted.ShouldBeFalse();

        gate.SetResult();
    }

    private static async Task<string?> ReadFirstDataLineAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                return null;
            }

            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                return line;
            }
        }

        return null;
    }

    private sealed class GatedChatClient(TaskCompletionSource gate) : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, "first ");
            await gate.Task.WaitAsync(cancellationToken);
            yield return new ChatResponseUpdate(ChatRole.Assistant, "second");
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class FixedKey(string key) : AgentIsolationKeyProvider
    {
        public override ValueTask<string?> GetIsolationKeyAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<string?>(key);
    }

    private sealed class RecordingStore : AgentSessionStore
    {
        public override ValueTask<AgentSession?> GetSessionAsync(
            AIAgent agent, AgentSessionStoreKey key, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AgentSession?>(null);

        public override ValueTask SaveSessionAsync(
            AIAgent agent, AgentSessionStoreKey key, AgentSession session, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public override ValueTask DeleteSessionAsync(
            AIAgent agent, AgentSessionStoreKey key, CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }

    private sealed class StubAuditPublisher : IAuditPublisher
    {
        public IAuditScope CurrentScope => throw new NotSupportedException("not used on the streaming path");

        public ValueTask PublishAsync(IAuditEvent auditEvent, CancellationToken ct = default) =>
            ValueTask.CompletedTask;
    }
}
#pragma warning restore MAAI001