using System.Text;
using Ai.Tests.Spikes;
using FSH.Modules.Ai.Services.Agent;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace Ai.Tests.Services.Agent;

public sealed class IterationLimitSummaryChatClientTests
{
    private const string ToolName = "read_file";
    private const string CallId = "call-1";
    private const string TargetPath = "a.txt";

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Limit_final_request_should_notify_the_model_and_return_its_summary(int maxIterations)
    {
        using ScriptedChatClient client = new(
            ToolName,
            CallId,
            TargetPath,
            toolIterations: maxIterations,
            summary: "Task unfinished. Next: retry the failed step. Continue?");
        using IterationLimitSummaryChatClient wrapper = new(client, maxIterations);
        AIAgent agent = wrapper.AsHarnessAgent(BuildOptions(maxIterations));
        AgentSession session = await agent.CreateSessionAsync();

        AgentResponse response = await agent.RunAsync("inspect the file", session);

        client.Calls.ShouldBe(maxIterations + 1);
        response.Text.ShouldContain("Task unfinished");
        (client.LastOptions!.Instructions ?? string.Empty).ShouldContain("tool-iteration limit");
        (client.LastOptions.Tools ?? []).Count.ShouldBe(0);
        client.LastMessages.SelectMany(m => m.Contents).OfType<FunctionResultContent>()
            .Count().ShouldBe(maxIterations);
    }

    [Fact]
    public async Task Blank_limit_summary_should_retry_once_without_tools()
    {
        using ScriptedChatClient client = new(
            ToolName,
            CallId,
            TargetPath,
            toolIterations: 2,
            blankSummary: true);
        using IterationLimitSummaryChatClient wrapper = new(client, maxIterations: 2);
        AIAgent agent = wrapper.AsHarnessAgent(BuildOptions(2));
        AgentSession session = await agent.CreateSessionAsync();

        AgentResponse response = await agent.RunAsync("inspect the file", session);

        client.Calls.ShouldBe(4);
        response.Text.ShouldBeEmpty();
        (client.LastOptions!.Instructions ?? string.Empty).ShouldContain("previous wrap-up was empty");
        client.LastOptions.ToolMode.ShouldBe(ChatToolMode.None);
        client.LastOptions.MaxOutputTokens.ShouldBe(512);
        (client.LastOptions.Tools ?? []).Count.ShouldBe(0);
    }

    [Fact]
    public async Task Streaming_limit_summary_should_use_the_same_notification_path()
    {
        using ScriptedChatClient client = new(
            ToolName,
            CallId,
            TargetPath,
            toolIterations: 2,
            summary: "Task unfinished. Next: retry. Continue?");
        using IterationLimitSummaryChatClient wrapper = new(client, maxIterations: 2);
        AIAgent agent = wrapper.AsHarnessAgent(BuildOptions(2));
        AgentSession session = await agent.CreateSessionAsync();
        StringBuilder text = new();

        await foreach (AgentResponseUpdate update in agent.RunStreamingAsync("inspect the file", session))
        {
            text.Append(update.Text);
        }

        client.Calls.ShouldBe(3);
        text.ToString().ShouldContain("Task unfinished");
        (client.LastOptions!.Instructions ?? string.Empty).ShouldContain("tool-iteration limit");
    }

    [Fact]
    public async Task Limit_final_request_should_notify_when_non_function_tools_remain()
    {
        using ScriptedChatClient client = new(
            ToolName,
            CallId,
            TargetPath,
            toolIterations: 1,
            summary: "Task unfinished. Next: retry. Continue?");
        using IterationLimitSummaryChatClient wrapper = new(client, maxIterations: 1);
        AIAgent agent = wrapper.AsHarnessAgent(BuildOptions(1, includeNonFunctionTool: true));
        AgentSession session = await agent.CreateSessionAsync();

        AgentResponse response = await agent.RunAsync("inspect the file", session);

        response.Text.ShouldContain("Task unfinished");
        (client.LastOptions!.Instructions ?? string.Empty).ShouldContain("tool-iteration limit");
        IList<AITool> finalTools = client.LastOptions.Tools ?? [];
        finalTools.OfType<AIFunctionDeclaration>().ShouldBeEmpty();
        finalTools.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Streaming_limit_failure_should_flush_partial_summary_and_usage()
    {
        OperationCanceledException failure = new("stopped");
        using ScriptedChatClient client = new(
            ToolName,
            CallId,
            TargetPath,
            toolIterations: 1,
            streamingSummaryFailure: failure,
            summaryUsage: new UsageDetails { InputTokenCount = 7, OutputTokenCount = 3 });
        using IterationLimitSummaryChatClient wrapper = new(client, maxIterations: 1);
        AIAgent agent = wrapper.AsHarnessAgent(BuildOptions(1));
        AgentSession session = await agent.CreateSessionAsync();
        StringBuilder text = new();
        UsageDetails? usage = null;

        OperationCanceledException thrown = await Should.ThrowAsync<OperationCanceledException>(async () =>
        {
            await foreach (AgentResponseUpdate update in agent.RunStreamingAsync("inspect the file", session))
            {
                text.Append(update.Text);
                foreach (UsageContent content in update.Contents.OfType<UsageContent>())
                {
                    usage ??= new UsageDetails();
                    usage.Add(content.Details);
                }
            }
        });

        thrown.ShouldNotBeNull();
        text.ToString().ShouldBe("partial");
        usage!.InputTokenCount.ShouldBe(7);
        usage.OutputTokenCount.ShouldBe(3);
        client.Calls.ShouldBe(2);
    }

    [Fact]
    public async Task Early_normal_finish_should_not_claim_the_limit_was_reached()
    {
        using ScriptedChatClient client = new(ToolName, CallId, TargetPath, summary: "done");
        using IterationLimitSummaryChatClient wrapper = new(client, maxIterations: 3);
        AIAgent agent = wrapper.AsHarnessAgent(BuildOptions(3));
        AgentSession session = await agent.CreateSessionAsync();

        AgentResponse response = await agent.RunAsync("inspect the file", session);

        client.Calls.ShouldBe(2);
        response.Text.ShouldBe("done");
        (client.LastOptions!.Instructions ?? string.Empty).ShouldNotContain("tool-iteration limit");
    }

    private static HarnessAgentOptions BuildOptions(int maxIterations, bool includeNonFunctionTool = false)
    {
        IList<AITool> tools =
        [
            AIFunctionFactory.Create(
                (string path, string content) => "read",
                ToolName,
                "Reads a test file."),
        ];
        if (includeNonFunctionTool)
        {
            tools.Add(new NonFunctionTool());
        }

        return new HarnessAgentOptions
        {
            Name = "iteration-limit-test",
            ChatOptions = new ChatOptions { Tools = tools },
            MaximumIterationsPerRequest = maxIterations,
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            DisableWebSearch = true,
            DisableOpenTelemetry = true,
        };
    }

    private sealed class NonFunctionTool : AITool
    {
    }
}
