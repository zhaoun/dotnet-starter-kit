using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AGUI.Abstractions;
using FSH.Modules.Ai.Services.Agent;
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
using Microsoft.Extensions.Logging;

namespace Ai.Tests.Spikes;

// WP0 探针：AG-UI 宿主的真实线上行为。事件字面量、partition 形状、审批恢复全部从这里抓，
// 前端类型照抄这些断言，不凭协议记忆写死。
#pragma warning disable MAAI001
public sealed class AguiHostingProbeTests(ITestOutputHelper output)
{
    private const string ToolName = "write_file";
    private const string CallId = "call-1";
    private const string TargetPath = "a.txt";
    private const string AgentName = "ai";

    [Fact]
    public async Task Host_should_stream_agui_events_and_record_the_session_key()
    {
        RecordingStore store = new();
        await using ProbeHost host = await ProbeHost.StartAsync(store, output);

        string threadId = Guid.CreateVersion7().ToString();
        string body = await host.PostAgentAsync($$"""
            {"threadId":"{{threadId}}","runId":"run-1","state":{},"tools":[],"context":[],
             "messages":[{"id":"m1","role":"user","content":"write a.txt"}]}
            """);

        output.WriteLine("=== RAW SSE ===");
        output.WriteLine(body);

        // Wire facts the frontend types are copied from. Frames are bare "data:" lines with no
        // "event:" name, so the discriminator is the JSON "type" field.
        body.ShouldContain("\"type\":\"RUN_STARTED\"");
        body.ShouldContain("\"type\":\"TOOL_CALL_START\"");
        body.ShouldContain("\"type\":\"TOOL_CALL_ARGS\"");
        body.ShouldContain("\"type\":\"TOOL_CALL_END\"");
        body.ShouldContain("\"type\":\"RUN_FINISHED\"");
        body.ShouldContain("\"outcome\":{\"type\":\"interrupt\"");
        body.ShouldContain("\"reason\":\"tool_call\"");
        body.ShouldContain("\"toolCallId\":\"call-1\"");

        // The interrupt id is prefixed by the function-invoking client; it is NOT the raw call id.
        body.ShouldContain("\"id\":\"ficc_call-1\"");

        store.SessionIds.ShouldContain(threadId);

        // The host wraps the keyed store and adds exactly one partition named "isolation",
        // carrying whatever our AgentIsolationKeyProvider returned.
        store.PartitionDumps.ShouldAllBe(p => p == "isolation=tenant-a:user-1");
        host.ToolExecutions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Iteration_limit_should_stream_the_model_wrap_up_before_success()
    {
        RecordingStore store = new();
        await using ProbeHost host = await ProbeHost.StartAsync(store, output, iterationLimit: true);
        string body = await host.PostAgentAsync("""
            {"threadId":"t-limit","runId":"r-limit","state":{},"tools":[],"context":[],
             "messages":[{"id":"m1","role":"user","content":"inspect the file"}]}
            """);

        body.ShouldContain("\"type\":\"TOOL_CALL_RESULT\"");
        body.ShouldContain("Task unfinished");
        body.ShouldContain("Next: retry");
        body.ShouldContain("Continue?");
        body.ShouldContain("\"type\":\"RUN_FINISHED\"");
        host.LimitClient!.Calls.ShouldBe(3);
    }

    private sealed class RecordingStore : AgentSessionStore
    {
        // Load-bearing: the AG-UI resume path puts InterruptResponseContent into the session, and
        // MAF's default polymorphic AIContent resolver does not know that type. Without this
        // registration SaveSessionAsync throws NotSupportedException mid-stream.
        private static readonly JsonSerializerOptions SessionJson = CreateSessionJson();

        private readonly Dictionary<string, JsonElement> _saved = [];

        public List<string> SessionIds { get; } = [];

        public List<string> PartitionDumps { get; } = [];

        public int Saves { get; private set; }

        public override async ValueTask<AgentSession?> GetSessionAsync(
            AIAgent agent,
            AgentSessionStoreKey key,
            CancellationToken cancellationToken = default)
        {
            SessionIds.Add(key.SessionId);
            PartitionDumps.Add(key.Partitions is null
                ? "(null)"
                : string.Join(",", key.Partitions.Select(p => $"{p.Key}={p.Value}")));

            return _saved.TryGetValue(key.SessionId, out JsonElement json)
                ? await agent.DeserializeSessionAsync(json, SessionJson, cancellationToken)
                : null;
        }

        public override async ValueTask SaveSessionAsync(
            AIAgent agent,
            AgentSessionStoreKey key,
            AgentSession session,
            CancellationToken cancellationToken = default)
        {
            Saves++;
            _saved[key.SessionId] = await agent.SerializeSessionAsync(session, SessionJson, cancellationToken);
        }

        public override ValueTask DeleteSessionAsync(
            AIAgent agent,
            AgentSessionStoreKey key,
            CancellationToken cancellationToken = default)
        {
            _saved.Remove(key.SessionId);
            return ValueTask.CompletedTask;
        }

        private static JsonSerializerOptions CreateSessionJson()
        {
            // AgentJsonUtilities is internal, so start from plain options: AIContent's polymorphism
            // is attribute-driven, and this call adds the two AG-UI interrupt types to it.
            JsonSerializerOptions options = new();
            AGUIJsonUtilities.RegisterInterruptContentTypes(options);
            return options;
        }
    }

    private sealed class ProbeHost : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _http;
        private readonly ITestOutputHelper _output;
        private int _requests;

        private ProbeHost(WebApplication app, HttpClient http, ITestOutputHelper output, List<string> executions)
        {
            _app = app;
            _http = http;
            _output = output;
            ToolExecutions = executions;
        }

        public List<string> ToolExecutions { get; }

        public ScriptedChatClient? LimitClient { get; private set; }

        public static async Task<ProbeHost> StartAsync(
            RecordingStore store,
            ITestOutputHelper output,
            bool iterationLimit = false)
        {
            List<string> executions = [];
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
#pragma warning disable CA2000 // Ownership transfers to the logging infrastructure.
            builder.Logging.AddProvider(new OutputLoggerProvider(output));
#pragma warning restore CA2000
            builder.Services.AddAGUIServer();
            builder.Services.AddSingleton(store);
            builder.Services.AddKeyedScoped<AgentSessionStore>(AgentName, (sp, _) => sp.GetRequiredService<RecordingStore>());
            builder.Services.AddScoped<AgentIsolationKeyProvider>(_ => new FixedIsolationKeyProvider("tenant-a:user-1"));

            WebApplication app = builder.Build();
            ProbeHost host = new(app, new HttpClient(), output, executions);
#pragma warning disable CA2000 // Ownership transfers to the agent, which the host owns per request.
            app.MapAGUIServer("/agent", _ =>
            {
                if (iterationLimit)
                {
                    ScriptedChatClient limitClient = new(
                        "read_file",
                        CallId,
                        TargetPath,
                        toolIterations: 2,
                        summary: "Task unfinished. Next: retry the failed step. Continue?");
                    host.LimitClient = limitClient;
                    IterationLimitSummaryChatClient wrapper = new(limitClient, maxIterations: 2);
                    return wrapper.AsHarnessAgent(BuildLimitOptions());
                }

                int call = Interlocked.Increment(ref host._requests);
                ScriptedChatClient client = new(ToolName, CallId, TargetPath, startAtCall: call == 1 ? 1 : 2);
                return client.AsHarnessAgent(BuildOptions(executions));
            });
#pragma warning restore CA2000

            await app.StartAsync();

            IServer server = app.Services.GetRequiredService<IServer>();
            string address = server.Features.Get<IServerAddressesFeature>()!.Addresses.First();
            output.WriteLine($"=== LISTENING {address} ===");
            host._http.BaseAddress = new Uri(address);
            return host;
        }

        public async Task<string> PostAgentAsync(string json)
        {
            using HttpRequestMessage request = new(HttpMethod.Post, "/agent")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

            using HttpResponseMessage response = await _http.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();
            _output.WriteLine($"=== STATUS {(int)response.StatusCode} ===");
            return body;
        }

        public async ValueTask DisposeAsync()
        {
            _http.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        // The scripted model emits a tool call on its first invocation and text afterwards, so a
        // resume request (a second HTTP request) starts its client past the tool-call step.
        private static HarnessAgentOptions BuildOptions(List<string> executions) => new()
        {
            Name = AgentName,
            ChatOptions = new ChatOptions
            {
                Tools =
                [
                    new ApprovalRequiredAIFunction(AIFunctionFactory.Create(
                        (string path, string content) =>
                        {
                            executions.Add(path);
                            return "written";
                        },
                        ToolName,
                        "Writes a file into the agent workspace.")),
                ],
            },
            MaximumIterationsPerRequest = 4,
            ChatHistoryProvider = new StatelessHistoryProvider(),
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableOpenTelemetry = true,
        };

        private static HarnessAgentOptions BuildLimitOptions() => new()
        {
            Name = AgentName,
            ChatOptions = new ChatOptions
            {
                Tools =
                [
                    AIFunctionFactory.Create(
                        (string path, string content) => "read",
                        "read_file",
                        "Reads a test file."),
                ],
            },
            MaximumIterationsPerRequest = 2,
            ChatHistoryProvider = new StatelessHistoryProvider(),
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableOpenTelemetry = true,
        };

        // The default InMemoryChatHistoryProvider keeps messages in the session StateBag and
        // serializes them with its own options, which do not know the AG-UI interrupt content
        // types. Our real provider is EF-backed and keeps nothing in the StateBag; this stands in
        // for it so the probe tests the shape we will actually ship.
        private sealed class StatelessHistoryProvider : ChatHistoryProvider
        {
            protected override ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(
                InvokingContext context,
                CancellationToken cancellationToken = default) =>
                ValueTask.FromResult<IEnumerable<ChatMessage>>([]);

            protected override ValueTask StoreChatHistoryAsync(
                InvokedContext context,
                CancellationToken cancellationToken = default) =>
                ValueTask.CompletedTask;
        }

        private sealed class FixedIsolationKeyProvider(string key) : AgentIsolationKeyProvider
        {
            public override ValueTask<string?> GetIsolationKeyAsync(CancellationToken cancellationToken = default) =>
                ValueTask.FromResult<string?>(key);
        }
    }

    private sealed class OutputLoggerProvider(ITestOutputHelper output) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new OutputLogger(output, categoryName);

        public void Dispose()
        {
        }

        private sealed class OutputLogger(ITestOutputHelper output, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                {
                    return;
                }

                output.WriteLine($"[{logLevel}] {category}: {formatter(state, exception)}");
                if (exception is not null)
                {
                    output.WriteLine(exception.ToString());
                }
            }
        }
    }
}
#pragma warning restore MAAI001