using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.RuntimeSettings;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Exceptions;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Ai.Services.Agent.Tools;
using FSH.Modules.Ai.Services.Agent.Extensions;
using FSH.Modules.Ai.Services.Sandboxes;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services.Agent;

internal interface IAiAgentFactory
{
    /// <summary>
    /// Resolves the effective model, pins it when the caller asked for one, and builds the agent for
    /// this request. Also publishes the session identity the store validates against.
    /// </summary>
    Task<AIAgent> CreateAsync(AiConversation conversation, string? requestedModelId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Builds a <see cref="HarnessAgent"/> over the cached chat client. The client factory stays a
/// singleton because it owns the HTTP pipelines; the agent itself is per-request because its tools,
/// instructions and model depend on the caller.
/// </summary>
internal sealed class AiAgentFactory(
    AiChatClientFactory chatClientFactory,
    AiModelAccessService accessService,
    IOptions<AiOptions> options,
    AiAgentSessionContext sessionContext,
    AiChatHistoryProvider historyProvider,
    FSH.Framework.Core.Context.ICurrentUser currentUser,
    AiTranscriptWriter writer,
    AiSandboxClient sandboxClient,
    AgentTools agentTools,
    IAiRuntimeSettingsProvider runtimeSettings,
    AiDbContext dbContext,
    Services.Agent.Extensions.AiExtensionRuntime extensionRuntime) : IAiAgentFactory
{
    /// <summary>Bumping this invalidates every stored session, which is the point after a tool change.</summary>
    private const string AgentDefinitionVersion = "1";

    public const string AgentName = "ai";

    private const string WrapUpInstructions =
        "If the runtime explicitly notifies you that the tool-iteration limit has been reached, stop using tools and "
        + "give only a brief wrap-up in the user's language: state that the task is unfinished, give the next plan, "
        + "and ask whether to continue. Never claim the limit was reached without that runtime notification.";

    public async Task<AIAgent> CreateAsync(
        AiConversation conversation,
        string? requestedModelId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);

        AiOptions settings = options.Value;
        AiModelAccess access = await accessService.ResolveForCurrentUserAsync(cancellationToken).ConfigureAwait(false);

        string effectiveModelId = await ResolveModelAsync(conversation, requestedModelId, access, settings, cancellationToken)
            .ConfigureAwait(false);

        AiResolvedProvider resolved = chatClientFactory.ResolveProvider(effectiveModelId);
        string? tenantId = currentUser.GetTenant();
        string? configuredInstructions = AiOptions.OrDefault(settings.ResolveTenant(tenantId)?.Instructions, settings.Instructions);
        string instructions = string.IsNullOrWhiteSpace(configuredInstructions)
            ? WrapUpInstructions
            : configuredInstructions + "\n\n" + WrapUpInstructions;

        IReadOnlyList<AiExtensionDefinition> extensions = sandboxClient.IsConfigured
            ? await extensionRuntime.GetEnabledAsync(cancellationToken).ConfigureAwait(false)
            : [];
        string routingInstructions = AiExtensionRuntime.RoutingInstructions(extensions);
        if (routingInstructions.Length > 0)
        {
            instructions += "\n\n" + routingInstructions;
        }

        sessionContext.Fingerprint = Fingerprint(
            effectiveModelId, resolved.ChatModel, instructions, ToolsetSignature(extensions));
        sessionContext.EndpointHash = resolved.EndpointHash;
        sessionContext.ModelId = resolved.ChatModel;

        int maxIterations = await runtimeSettings.GetMaxIterationsAsync(cancellationToken).ConfigureAwait(false);
        IChatClient client = chatClientFactory.CreateChatClient(effectiveModelId);
#pragma warning disable CA2000 // Ownership transfers to the per-request agent.
        IChatClient reasoningClient = new AiReasoningContentChatClient(client);
        IChatClient summarizingClient = new IterationLimitSummaryChatClient(reasoningClient, maxIterations);
#pragma warning restore CA2000
        bool autoApprove = conversation.ApprovalMode == AiApprovalMode.AutoApprove;
        AIAgent agent = summarizingClient.AsHarnessAgent(BuildOptions(instructions, maxIterations, extensions, autoApprove));

        return new AiUsageAccountingAgent(agent, dbContext, currentUser, sessionContext, writer);
    }

    private HarnessAgentOptions BuildOptions(
        string? instructions, int maxIterations, IReadOnlyList<AiExtensionDefinition> extensions, bool autoApprove)
    {
#pragma warning disable CA2000 // Ownership transfers to the per-request agent.
        AgentSkillsProvider? skills = AiExtensionRuntime.CreateSkillsProvider(extensions, agentTools.RunSkillScriptAsync, autoApprove);
#pragma warning restore CA2000
        return new HarnessAgentOptions
        {
            Name = AgentName,
            HarnessInstructions = instructions,
            ChatOptions = new ChatOptions { Tools = [.. Tools(extensions, autoApprove)] },
            ChatHistoryProvider = historyProvider,
            MaximumIterationsPerRequest = maxIterations,
            ToolApprovalAgentOptions = new ToolApprovalAgentOptions { MaxAutoApprovalIterations = maxIterations },
            AIContextProviders = skills is null ? [] : [skills],
            DisableTodoProvider = true,
            DisableAgentModeProvider = true,
            DisableFileMemory = true,
            DisableAgentSkillsProvider = true,
            // Outbound network is a red line: the host adds a web-search tool whenever the client supports it.
            DisableWebSearch = true,
            DisableOpenTelemetry = true,
        };
    }

    private async Task<string> ResolveModelAsync(
        AiConversation conversation,
        string? requestedModelId,
        AiModelAccess access,
        AiOptions settings,
        CancellationToken cancellationToken)
    {
        string? requested = string.IsNullOrWhiteSpace(requestedModelId) ? null : requestedModelId.Trim();

        if (requested is not null)
        {
            if (settings.ResolveModel(requested) is null)
            {
                throw new AiNotConfiguredException().Localized<AiResources>("Ai.ModelUnavailable");
            }

            if (!access.AllowedModelIds.Contains(requested))
            {
                throw new CustomException(
                    "You do not have access to the selected AI model.",
                    (IEnumerable<string>?)null,
                    System.Net.HttpStatusCode.Forbidden)
                    .Localized<AiResources>("Ai.ModelForbidden");
            }

            if (!settings.IsConfigured(requested))
            {
                throw new AiNotConfiguredException().Localized<AiResources>("Ai.NotConfigured");
            }

            conversation.PinModel(requested);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return requested;
        }

        if (!string.IsNullOrWhiteSpace(conversation.ModelId))
        {
            if (settings.ResolveModel(conversation.ModelId) is null)
            {
                throw new AiNotConfiguredException().Localized<AiResources>("Ai.ModelUnavailable");
            }

            if (!access.AllowedModelIds.Contains(conversation.ModelId))
            {
                throw new CustomException(
                    "You do not have access to the model pinned to this conversation.",
                    (IEnumerable<string>?)null,
                    System.Net.HttpStatusCode.Forbidden)
                    .Localized<AiResources>("Ai.ModelForbidden");
            }

            return conversation.ModelId;
        }

        return access.DefaultModelId
            ?? throw new AiNotConfiguredException().Localized<AiResources>("Ai.NotConfigured");
    }

    /// <summary>
    /// The capability gate. With no sandbox configured the agent gets no file tools at all — never a
    /// fallback that reads bytes inside this process. The signature feeds the fingerprint, so turning
    /// the capability on or off invalidates stored sessions instead of resuming into a different toolset.
    /// </summary>
    private string ToolsetSignature(IReadOnlyList<AiExtensionDefinition> extensions) =>
        sandboxClient.IsConfigured
            ? $"{AgentTools.ToolsetSignature}|extensions:{AiExtensionRuntime.Fingerprint(extensions)}"
            : "none";

    private IReadOnlyList<AITool> Tools(
        IReadOnlyList<AiExtensionDefinition> extensions, bool autoApprove) =>
        sandboxClient.IsConfigured
            ? agentTools.Create(AiExtensionRuntime.ToolIds(extensions), autoApprove)
            : [];

    private static string Fingerprint(
        string modelId, string vendorModel, string? instructions, string toolsetSignature)
    {
        string material = string.Create(
            CultureInfo.InvariantCulture,
            $"{AgentDefinitionVersion}|{modelId}|{vendorModel}|{instructions}|{toolsetSignature}");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }
}