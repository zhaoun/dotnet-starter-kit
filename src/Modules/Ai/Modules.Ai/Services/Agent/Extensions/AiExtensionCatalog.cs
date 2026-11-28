using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services.Agent.Extensions;

public sealed partial class AiExtensionCatalog
{
    private readonly IOptions<AiOptions> _options;
    private readonly ILogger<AiExtensionCatalog> _logger;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<string> KnownTools = new(StringComparer.Ordinal)
    {
        "read_file", "execute_script", "write_file", "save_artifact", "run_skill_script",
    };

    private readonly Dictionary<string, AiExtensionDefinition> _extensions =
        new(StringComparer.OrdinalIgnoreCase);

    public bool IsEnabled => _options.Value.Extensions.Enabled;
    public IReadOnlyList<AiExtensionDefinition> GetAll() =>
        _extensions.Values.OrderBy(x => x.Manifest.Id, StringComparer.Ordinal).ToArray();

    public AiExtensionCatalog(IOptions<AiOptions> options, ILogger<AiExtensionCatalog> logger)
    {
        _options = options;
        _logger = logger;
        string root = Path.Combine(AppContext.BaseDirectory, "Extensions");
        if (!Directory.Exists(root))
        {
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("AI extension directory {Root} was not found; no extensions loaded.", root);
            }
            return;
        }

        foreach (string directory in Directory.EnumerateDirectories(root).OrderBy(x => x, StringComparer.Ordinal))
        {
            try
            {
                AiExtensionDefinition definition = Load(directory);
                _extensions.Add(definition.Manifest.Id, definition);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException
                or InvalidDataException or ArgumentException)
            {
                _logger.LogWarning(ex, "Ignoring invalid AI extension directory {Directory}.", directory);
            }
        }

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Loaded {Count} AI extensions from {Root}.", _extensions.Count, root);
        }
    }

    public AiExtensionDefinition? Get(string extensionId) =>
        _extensions.TryGetValue(extensionId, out AiExtensionDefinition? extension) ? extension : null;

    private static AiExtensionDefinition Load(string directory)
    {
        string manifestPath = Path.Combine(directory, "extension.json");
        AiExtensionManifest manifest = JsonSerializer.Deserialize<AiExtensionManifest>(
            File.ReadAllText(manifestPath), Json) ?? throw new InvalidDataException("extension.json is empty.");
        Validate(manifest, directory);

        string fingerprint = Fingerprint(directory);
        return new AiExtensionDefinition(manifest, Path.GetFullPath(directory), fingerprint);
    }

    private static void Validate(AiExtensionManifest manifest, string directory)
    {
        if (!NamePattern().IsMatch(manifest.Id) || !string.Equals(manifest.Id, Path.GetFileName(directory), StringComparison.Ordinal))
        {
            throw new InvalidDataException("Extension id must be kebab-case and match its directory name.");
        }

        if (string.IsNullOrWhiteSpace(manifest.Name) || !SemVerPattern().IsMatch(manifest.Version)
            || string.IsNullOrWhiteSpace(manifest.Description) || manifest.Capabilities is null
            || manifest.Capabilities.Count == 0)
        {
            throw new InvalidDataException("Extension name, SemVer version, description and capabilities are required.");
        }

        HashSet<string> capabilityIds = new(StringComparer.Ordinal);
        foreach (AiCapabilityContract capability in manifest.Capabilities)
        {
            if (capability is null || !NamePattern().IsMatch(capability.Id) || !capabilityIds.Add(capability.Id)
                || string.IsNullOrWhiteSpace(capability.Kind)
                || capability.Triggers is null || capability.Inputs is null || capability.Inputs.Count == 0
                || capability.Outputs is null || capability.Outputs.Count == 0
                || capability.Environment is null || string.IsNullOrWhiteSpace(capability.Environment.Execution)
                || string.IsNullOrWhiteSpace(capability.Environment.Runtime) || capability.Environment.Packages is null
                || capability.Environment.Packages.Any(string.IsNullOrWhiteSpace)
                || string.IsNullOrWhiteSpace(capability.Environment.Network)
                || capability.Permissions is null || capability.Permissions.Count == 0
                || capability.Permissions.Any(string.IsNullOrWhiteSpace)
                || capability.Tools is null || capability.Tools.Count == 0
                || capability.Tools.Any(string.IsNullOrWhiteSpace)
                || string.IsNullOrWhiteSpace(capability.Skill) || capability.Scripts is null || capability.Scripts.Count == 0
                || capability.Scripts.Any(string.IsNullOrWhiteSpace)
                || capability.Steps is null || capability.Steps.Count == 0 || capability.Steps.Any(string.IsNullOrWhiteSpace)
                || capability.Validation is null || capability.Validation.Count == 0
                || capability.Validation.Any(string.IsNullOrWhiteSpace)
                || capability.Recovery is null || string.IsNullOrWhiteSpace(capability.Recovery.FallbackTool)
                || !KnownTools.Contains(capability.Recovery.FallbackTool) || capability.Recovery.MaxAutomaticRetries < 0
                || capability.Autonomy is null || capability.Autonomy.AllowedDeviations is null
                || capability.Autonomy.AllowedDeviations.Any(string.IsNullOrWhiteSpace)
                || capability.Autonomy.ForbiddenDeviations is null
                || capability.Autonomy.ForbiddenDeviations.Any(string.IsNullOrWhiteSpace)
                || capability.Inputs.Any(x => x is null || string.IsNullOrWhiteSpace(x.Name) || string.IsNullOrWhiteSpace(x.Type))
                || capability.Outputs.Any(x => x is null || string.IsNullOrWhiteSpace(x.Type) || string.IsNullOrWhiteSpace(x.Destination))
                || capability.Triggers.FileExtensions.Any(string.IsNullOrWhiteSpace)
                || capability.Triggers.MimeTypes.Any(string.IsNullOrWhiteSpace)
                || capability.Triggers.Intents.Any(string.IsNullOrWhiteSpace))
            {
                throw new InvalidDataException($"Capability {capability?.Id} has an incomplete contract.");
            }

            if (capability.Triggers.FileExtensions is null || capability.Triggers.MimeTypes is null
                || capability.Triggers.Intents is null
                || capability.Triggers.FileExtensions.Count == 0 && capability.Triggers.MimeTypes.Count == 0
                && capability.Triggers.Intents.Count == 0)
            {
                throw new InvalidDataException($"Capability {capability.Id} has no routing triggers.");
            }

            string skillPath = ResolvePath(directory, capability.Skill);
            string skillFile = Path.Combine(skillPath, "SKILL.md");
            if (!File.Exists(skillFile)
                || !File.ReadAllText(skillFile).Contains($"name: {Path.GetFileName(skillPath)}", StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Capability {capability.Id} references an invalid Skill.");
            }

            foreach (string script in capability.Scripts)
            {
                if (!string.Equals(Path.GetExtension(script), ".py", StringComparison.OrdinalIgnoreCase)
                    || !File.Exists(ResolvePath(directory, script)))
                {
                    throw new InvalidDataException($"Capability {capability.Id} references an invalid script.");
                }
            }

            if (capability.Tools.Any(tool => !KnownTools.Contains(tool)))
            {
                throw new InvalidDataException($"Capability {capability.Id} references an unknown tool.");
            }
        }
    }

    private static string ResolvePath(string root, string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
        {
            throw new InvalidDataException("Extension capability paths must be relative.");
        }

        string fullPath = Path.GetFullPath(Path.Combine(root, relativePath));
        string fullRoot = Path.GetFullPath(root);
        string rootWithSeparator = fullRoot.TrimEnd(Path.DirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Extension capability path escapes its trusted root.");
        }

        string current = fullRoot;
        if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("Extension capability path contains a symbolic link.");
        }

        foreach (string segment in Path.GetRelativePath(fullRoot, fullPath)
                     .Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("Extension capability path contains a symbolic link.");
            }
        }

        return fullPath;
    }

    private static string Fingerprint(string directory)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in Directory.EnumerateFiles(directory, "*",
                     new EnumerationOptions
                     {
                         RecurseSubdirectories = true,
                         AttributesToSkip = FileAttributes.ReparsePoint,
                     })
                     .OrderBy(x => x, StringComparer.Ordinal))
        {
            byte[] path = Encoding.UTF8.GetBytes(Path.GetRelativePath(directory, file));
            hash.AppendData(path);
            hash.AppendData([0]);
            hash.AppendData(File.ReadAllBytes(file));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    [GeneratedRegex(@"^[a-z0-9]+(?:-[a-z0-9]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SemVerPattern();
}

public sealed record AiExtensionDefinition(
    AiExtensionManifest Manifest,
    string RootPath,
    string Fingerprint);
