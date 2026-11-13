using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Ai.Tests.Spikes;

// WP0 探针：HarnessAgent 拿不到 RequirePerServiceCallChatHistoryPersistence，所以刀2 是「每 run 落一次」。
// 这两条断言是那个选择的承重假设：审批挂起的 run 仍会 Store；反序列化的 session 自带完整历史。
public sealed class HistoryProviderContractProbeTests
{
    private const string ToolName = "write_file";
    private const string CallId = "call-1";
    private const string TargetPath = "a.txt";
    private const string Prompt = "write a.txt";

    [Fact]
    public async Task Suspending_run_should_still_store_chat_history()
    {
        RecordingHistoryProvider provider = new();
        using ScriptedChatClient client = new(ToolName, CallId, TargetPath);
        HarnessAgentOptions options = BuildOptions(BuildTool([]));
        options.ChatHistoryProvider = provider;

        AIAgent agent = client.AsHarnessAgent(options);
        AgentSession session = await agent.CreateSessionAsync();
        AgentResponse response = await agent.RunAsync(Prompt, session);

        response.Messages
            .SelectMany(m => m.Contents)
            .OfType<ToolApprovalRequestContent>()
            .ShouldNotBeEmpty();

        provider.StoreResponseCounts.ShouldNotBeEmpty();
        provider.ProvideRequestCounts.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Deserialized_session_should_carry_the_earlier_turn_into_the_next_model_call()
    {
        using ScriptedChatClient first = new(ToolName, CallId, TargetPath);
        AIAgent agent = first.AsHarnessAgent(BuildOptions(BuildTool([])));
        AgentSession session = await agent.CreateSessionAsync();
        AgentResponse response = await agent.RunAsync(Prompt, session);
        ToolApprovalRequestContent request = response.Messages
            .SelectMany(m => m.Contents)
            .OfType<ToolApprovalRequestContent>()
            .Single();

        JsonElement serialized = await agent.SerializeSessionAsync(session);

        using ScriptedChatClient resumed = new(ToolName, CallId, TargetPath, startAtCall: 2);
        AIAgent restoredAgent = resumed.AsHarnessAgent(BuildOptions(BuildTool([])));
        AgentSession restored = await restoredAgent.DeserializeSessionAsync(serialized);

        await restoredAgent.RunAsync(
            new ChatMessage(ChatRole.User, [request.CreateResponse(true)]),
            restored);

        // The resumed model call must still see the original prompt: history lives in the session,
        // not in the provider instance we handed to the first agent.
        resumed.LastMessages
            .SelectMany(m => m.Contents)
            .OfType<TextContent>()
            .ShouldContain(t => t.Text == Prompt);
    }

    private static ApprovalRequiredAIFunction BuildTool(List<string> executions) =>
        new(AIFunctionFactory.Create(
            (string path, string content) =>
            {
                executions.Add(path);
                return "written";
            },
            ToolName,
            "Writes a file into the agent workspace."));

    private static HarnessAgentOptions BuildOptions(AIFunction tool) => new()
    {
        Name = "history-probe",
        ChatOptions = new ChatOptions { Tools = [tool] },
        MaximumIterationsPerRequest = 4,
        DisableTodoProvider = true,
        DisableAgentModeProvider = true,
        DisableFileMemory = true,
        DisableAgentSkillsProvider = true,
        DisableWebSearch = true,
        DisableOpenTelemetry = true,
    };

    private sealed class RecordingHistoryProvider : ChatHistoryProvider
    {
        public List<int> ProvideRequestCounts { get; } = [];

        public List<int> StoreResponseCounts { get; } = [];

        protected override ValueTask<IEnumerable<ChatMessage>> ProvideChatHistoryAsync(
            InvokingContext context,
            CancellationToken cancellationToken = default)
        {
            ProvideRequestCounts.Add(context.RequestMessages.Count());
            return ValueTask.FromResult<IEnumerable<ChatMessage>>([]);
        }

        protected override ValueTask StoreChatHistoryAsync(
            InvokedContext context,
            CancellationToken cancellationToken = default)
        {
            StoreResponseCounts.Add(context.ResponseMessages?.Count() ?? -1);
            return ValueTask.CompletedTask;
        }
    }
}