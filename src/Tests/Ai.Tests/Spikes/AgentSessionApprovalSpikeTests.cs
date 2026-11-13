using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Ai.Tests.Spikes;

// 刀2-spike：证明审批挂起能跨序列化/跨 agent 实例恢复。fake client，无网络、无 Docker、无数据库。
public sealed class AgentSessionApprovalSpikeTests
{
    private const string ToolName = "write_file";
    private const string CallId = "call-1";
    private const string TargetPath = "a.txt";

    [Fact]
    public async Task Approval_gate_should_block_the_tool_until_it_is_approved()
    {
        List<string> executions = [];
        using ScriptedChatClient client = new(ToolName, CallId, TargetPath);
        AIAgent agent = client.AsHarnessAgent(BuildOptions(BuildTool(executions)));

        AgentSession session = await agent.CreateSessionAsync();
        AgentResponse response = await agent.RunAsync("write a.txt", session);

        ToolApprovalRequestContent request = PendingApproval(response);
        request.ToolCall.CallId.ShouldBe(CallId);
        ((FunctionCallContent)request.ToolCall).Name.ShouldBe(ToolName);
        executions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Pending_approval_should_survive_a_serialization_round_trip()
    {
        List<string> executions = [];
        using ScriptedChatClient client = new(ToolName, CallId, TargetPath);
        AIAgent agent = client.AsHarnessAgent(BuildOptions(BuildTool(executions)));

        AgentSession session = await agent.CreateSessionAsync();
        AgentResponse response = await agent.RunAsync("write a.txt", session);
        PendingApproval(response);

        JsonElement serialized = await agent.SerializeSessionAsync(session);
        serialized.GetRawText().ShouldContain(CallId);

        // A different agent instance stands in for a different process.
        using ScriptedChatClient restoredClient = new(ToolName, CallId, TargetPath);
        AIAgent restoredAgent = restoredClient.AsHarnessAgent(BuildOptions(BuildTool(executions)));
        AgentSession restored = await restoredAgent.DeserializeSessionAsync(serialized);

        JsonElement reserialized = await restoredAgent.SerializeSessionAsync(restored);
        reserialized.GetRawText().ShouldContain(CallId);
        reserialized.GetRawText().ShouldContain(ToolName);
    }

    [Fact]
    public async Task Restored_session_should_accept_the_approval_response_and_run_the_tool()
    {
        List<string> executions = [];
        using ScriptedChatClient client = new(ToolName, CallId, TargetPath);
        AIAgent agent = client.AsHarnessAgent(BuildOptions(BuildTool(executions)));

        AgentSession session = await agent.CreateSessionAsync();
        AgentResponse first = await agent.RunAsync("write a.txt", session);
        ToolApprovalRequestContent request = PendingApproval(first);

        JsonElement serialized = await agent.SerializeSessionAsync(session);

        // New client, new agent, new session object: the resumed turn starts at the model call that
        // follows the approval, so the scripted client skips its tool-call step.
        using ScriptedChatClient resumedClient = new(ToolName, CallId, TargetPath, startAtCall: 2);
        AIAgent restoredAgent = resumedClient.AsHarnessAgent(BuildOptions(BuildTool(executions)));
        AgentSession restored = await restoredAgent.DeserializeSessionAsync(serialized);

        AgentResponse resumed = await restoredAgent.RunAsync(
            new ChatMessage(ChatRole.User, [request.CreateResponse(true)]),
            restored);

        executions.ShouldContain(TargetPath);
        resumed.Text.ShouldContain("done");
    }

    // MAAI001: MAF marks the whole file-access subsystem experimental (store, options, provider).
    // Accepted deliberately — it is the capability we are buying the framework for. Scoped to this
    // probe rather than a project-wide NoWarn so any new experimental surface still fails the build.
#pragma warning disable MAAI001
    [Fact]
    public async Task File_access_store_should_compile_and_run_without_experimental_gating()
    {
        using ScriptedChatClient client = new(ToolName, CallId, TargetPath, startAtCall: 2);
        InMemoryAgentFileStore store = new();
        HarnessAgentOptions options = BuildOptions(BuildTool([]));
        options.FileAccessStore = store;
        options.FileAccessProviderOptions = new FileAccessProviderOptions { DisableWriteTools = true };

        AIAgent agent = client.AsHarnessAgent(options);
        AgentSession session = await agent.CreateSessionAsync();
        AgentResponse response = await agent.RunAsync("hello", session);

        response.Text.ShouldContain("done");
    }
#pragma warning restore MAAI001

    private static ToolApprovalRequestContent PendingApproval(AgentResponse response) =>
        response.Messages
            .SelectMany(message => message.Contents)
            .OfType<ToolApprovalRequestContent>()
            .Single();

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
        Name = "spike-agent",
        ChatOptions = new ChatOptions { Tools = [tool] },
        MaximumIterationsPerRequest = 4,
        DisableTodoProvider = true,
        DisableAgentModeProvider = true,
        DisableFileMemory = true,
        DisableAgentSkillsProvider = true,
        DisableWebSearch = true,
        DisableOpenTelemetry = true,
    };
}