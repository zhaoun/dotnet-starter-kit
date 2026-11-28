using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using FSH.Modules.Ai.Data;
using FSH.Modules.Ai.Domain;
using Microsoft.Agents.AI;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Ai.Services.Agent.Extensions;

internal sealed class AiExtensionRuntime(
    AiDbContext db,
    AiExtensionCatalog catalog)
{
    public async Task<IReadOnlyList<AiExtensionDefinition>> GetEnabledAsync(CancellationToken cancellationToken)
    {
        if (!catalog.IsEnabled)
        {
            return [];
        }

        Dictionary<string, AiExtensionState> states = await db.AiExtensionStates.AsNoTracking()
            .ToDictionaryAsync(x => x.ExtensionId, StringComparer.OrdinalIgnoreCase, cancellationToken)
            .ConfigureAwait(false);
        AiExtensionDefinition[] enabled = catalog.GetAll()
            .Where(x => states.GetValueOrDefault(x.Manifest.Id)?.Enabled ?? x.Manifest.EnabledByDefault)
            .ToArray();
        return enabled;
    }

    public static AgentSkillsProvider? CreateSkillsProvider(
        IReadOnlyList<AiExtensionDefinition> extensions,
        AgentFileSkillScriptRunner scriptRunner,
        bool autoApprove = false)
    {
        string[] roots = extensions
            .SelectMany(x => x.Manifest.Capabilities.Select(c =>
                Path.Combine(x.RootPath, Path.GetDirectoryName(c.Skill) ?? string.Empty)))
            .Where(x => x.Length > 0)
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (roots.Length == 0)
        {
            return null;
        }

#pragma warning disable CA2000 // Ownership transfers to the provider, then to the per-request agent.
        AgentFileSkillsSource source = new(
            roots,
            scriptRunner,
            new AgentFileSkillsSourceOptions { AllowedScriptExtensions = [".py"] });
        return new AgentSkillsProvider(
            source,
            new AgentSkillsProviderOptions
            {
                DisableLoadSkillApproval = true,
                DisableReadSkillResourceApproval = true,
                DisableRunSkillScriptApproval = autoApprove,
                IncludeDetailedErrors = true,
            },
            loggerFactory: null,
            ownsSource: true);
#pragma warning restore CA2000
    }

    public static IReadOnlyList<string> ToolIds(IReadOnlyList<AiExtensionDefinition> extensions) =>
        extensions.SelectMany(x => x.Manifest.Capabilities.SelectMany(c => c.Tools))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    public static string RoutingInstructions(IReadOnlyList<AiExtensionDefinition> extensions)
    {
        if (extensions.Count == 0)
        {
            return string.Empty;
        }

        StringBuilder text = new();
        text.AppendLine("Available extension capability contracts (choose automatically; do not ask the user to pick an extension):");
        foreach (AiExtensionDefinition extension in extensions)
        {
            foreach (AiCapabilityContract contract in extension.Manifest.Capabilities)
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"- {extension.Manifest.Id}/{contract.Id} ({contract.Kind})");
                text.AppendLine(CultureInfo.InvariantCulture, $"  triggers: {string.Join(", ", contract.Triggers.FileExtensions.Concat(contract.Triggers.MimeTypes).Concat(contract.Triggers.Intents))}");
                text.AppendLine(CultureInfo.InvariantCulture, $"  inputs: {string.Join(", ", contract.Inputs.Select(x => $"{x.Name}:{x.Type}{(x.Required ? "!" : "")}"))}");
                text.AppendLine(CultureInfo.InvariantCulture, $"  outputs: {string.Join(", ", contract.Outputs.Select(x => $"{x.Type}->{x.Destination}{(x.RequiresApproval ? " (approval)" : string.Empty)}"))}");
                text.AppendLine(CultureInfo.InvariantCulture, $"  environment: {contract.Environment.Execution}/{contract.Environment.Runtime}; packages={string.Join(",", contract.Environment.Packages)}; network={contract.Environment.Network}");
                text.AppendLine(CultureInfo.InvariantCulture, $"  permissions: {string.Join(", ", contract.Permissions)}; tools: {string.Join(", ", contract.Tools)}");
                text.AppendLine(CultureInfo.InvariantCulture, $"  steps: {string.Join(" -> ", contract.Steps)}");
                text.AppendLine(CultureInfo.InvariantCulture, $"  validation: {string.Join("; ", contract.Validation)}");
                text.AppendLine(CultureInfo.InvariantCulture, $"  recovery: fallback={contract.Recovery.FallbackTool}, retries={contract.Recovery.MaxAutomaticRetries}, preserveOriginal={contract.Recovery.PreserveOriginal}");
                text.AppendLine(CultureInfo.InvariantCulture, $"  autonomy: deviation={contract.Autonomy.AllowDeviation}; allowed={string.Join(",", contract.Autonomy.AllowedDeviations)}; forbidden={string.Join(",", contract.Autonomy.ForbiddenDeviations)}");
            }
        }

        return text.ToString().TrimEnd();
    }

    public static string Fingerprint(IReadOnlyList<AiExtensionDefinition> extensions)
    {
        string material = string.Join("|", extensions.Select(x =>
            $"{x.Manifest.Id}@{x.Manifest.Version}:{x.Fingerprint}:{string.Join(",", ToolIds(new[] { x }))}"));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }
}
