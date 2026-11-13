using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using FSH.Modules.Ai.Exceptions;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Ai.Services.Agent.Tools;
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
    AiDbContext dbContext) : IAiAgentFactory
{
    /// <summary>Bumping this invalidates every stored session, which is the point after a tool change.</summary>
    private const string AgentDefinitionVersion = "1";

    public const string AgentName = "ai";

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
        string? instructions = AiOptions.OrDefault(settings.ResolveTenant(tenantId)?.Instructions, settings.Instructions);

        sessionContext.Fingerprint = Fingerprint(effectiveModelId, resolved.ChatModel, instructions, ToolsetSignature);
        sessionContext.EndpointHash = resolved.EndpointHash;
        sessionContext.ModelId = resolved.ChatModel;

        IChatClient client = chatClientFactory.CreateChatClient(effectiveModelId);
        AIAgent agent = client.AsHarnessAgent(BuildOptions(instructions, settings));

        return new AiUsageAccountingAgent(agent, dbContext, currentUser, sessionContext, writer);
    }

    private HarnessAgentOptions BuildOptions(string? instructions, AiOptions settings) => new()
    {
        Name = AgentName,
        HarnessInstructions = instructions,
        ChatOptions = new ChatOptions { Tools = [.. Tools()] },
        ChatHistoryProvider = historyProvider,
        MaximumIterationsPerRequest = settings.MaxIterations,
        ToolApprovalAgentOptions = BuildApprovalOptions(settings),
        DisableTodoProvider = true,
        DisableAgentModeProvider = true,
        DisableFileMemory = true,
        DisableAgentSkillsProvider = true,
        // Outbound network is a red line: the host adds a web-search tool whenever the client supports it.
        DisableWebSearch = true,
        DisableOpenTelemetry = true,
    };

    /// <summary>
    /// A second, independent iteration cap. <c>MaximumIterationsPerRequest</c> bounds the tool loop
    /// inside one run, but every auto-approved re-invocation starts a NEW run, so that cap does not
    /// bound it — without this one an approval-free tool chain can re-invoke without limit.
    /// </summary>
    // MAAI001: ToolApprovalAgentOptions is experimental; scoped to this method.
#pragma warning disable MAAI001
    internal static ToolApprovalAgentOptions BuildApprovalOptions(AiOptions settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return new ToolApprovalAgentOptions
        {
            MaxAutoApprovalIterations = settings.MaxIterations,
        };
    }
#pragma warning restore MAAI001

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
    private string ToolsetSignature => sandboxClient.IsConfigured ? AgentTools.ToolsetSignature : "none";

    private IReadOnlyList<AITool> Tools() => sandboxClient.IsConfigured ? agentTools.Create() : [];

    private static string Fingerprint(
        string modelId, string vendorModel, string? instructions, string toolsetSignature)
    {
        string material = string.Create(
            CultureInfo.InvariantCulture,
            $"{AgentDefinitionVersion}|{modelId}|{vendorModel}|{instructions}|{toolsetSignature}");

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }
}