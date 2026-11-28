using FSH.Framework.Core.Exceptions;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.Services;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxTools;
using FSH.Modules.Ai.Localization;
using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using Microsoft.Extensions.Options;
using System.Net;
using TencentCloud.Ags.V20250920;
using TencentCloud.Ags.V20250920.Models;
using TencentCloud.Common;

namespace FSH.Modules.Ai.Services.Sandboxes;

internal interface IAgsSandboxToolGateway
{
    Task<DescribeSandboxToolListResponse> ListAsync(DescribeSandboxToolListRequest request);

    Task<CreateSandboxToolResponse> CreateAsync(CreateSandboxToolRequest request);

    Task<UpdateSandboxToolResponse> UpdateAsync(UpdateSandboxToolRequest request);

    Task<DeleteSandboxToolResponse> DeleteAsync(DeleteSandboxToolRequest request);
}

internal sealed class AgsSandboxToolGateway(IAiSandboxClientFactory clients, IOptions<AiOptions> options)
    : IAgsSandboxToolGateway
{
    private AgsClient Client => clients.Create(options.Value.Sandbox);

    public Task<DescribeSandboxToolListResponse> ListAsync(DescribeSandboxToolListRequest request) =>
        Client.DescribeSandboxToolList(request);

    public Task<CreateSandboxToolResponse> CreateAsync(CreateSandboxToolRequest request) =>
        Client.CreateSandboxTool(request);

    public Task<UpdateSandboxToolResponse> UpdateAsync(UpdateSandboxToolRequest request) =>
        Client.UpdateSandboxTool(request);

    public Task<DeleteSandboxToolResponse> DeleteAsync(DeleteSandboxToolRequest request) =>
        Client.DeleteSandboxTool(request);
}

internal sealed class AiSandboxToolManager(
    IAgsSandboxToolGateway gateway,
    IOptions<AiOptions> options) : IAiSandboxToolManager
{
    private static readonly HashSet<string> ToolTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "browser", "code-interpreter", "mobile", "osworld", "custom", "swebench", "aio", "android-world", "waa",
    };

    private static readonly HashSet<string> NetworkModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "PUBLIC", "VPC", "SANDBOX",
    };

    public async ValueTask<PagedResponse<AiSandboxToolDto>> ListAsync(
        ListAiSandboxToolsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        EnsureConfigured();

        DescribeSandboxToolListResponse response;
        try
        {
            response = await gateway.ListAsync(new DescribeSandboxToolListRequest
            {
                Offset = 0,
                Limit = 100,
            }).ConfigureAwait(false);
        }
        catch (TencentCloudSDKException exception)
        {
            throw MapException(exception);
        }

        string configuredTool = options.Value.Sandbox.Template?.Trim() ?? string.Empty;
        IEnumerable<AiSandboxToolDto> tools = (response.SandboxToolSet ?? [])
            .Select(tool => Map(tool, configuredTool))
            .Where(tool => Matches(tool, query))
            .OrderByDescending(tool => tool.CreatedAtUtc);

        List<AiSandboxToolDto> all = tools.ToList();
        int page = Math.Max(query.PageNumber ?? 1, 1);
        int size = Math.Clamp(query.PageSize ?? 20, 1, 100);
        int offset = (int)Math.Clamp((long)(page - 1) * size, 0, int.MaxValue);
        return new PagedResponse<AiSandboxToolDto>
        {
            Items = all.Skip(offset).Take(size).ToList(),
            PageNumber = page,
            PageSize = size,
            TotalCount = all.Count,
            TotalPages = (int)Math.Ceiling(all.Count / (double)size),
        };
    }

    public async ValueTask<AiSandboxToolDto> CreateAsync(
        CreateAiSandboxToolCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        EnsureConfigured();
        ValidateToolName(command.ToolName);
        if (!ToolTypes.Contains(command.ToolType))
        {
            throw Invalid("ToolType");
        }

        ValidateNetworkMode(command.NetworkMode);

        if (command.DefaultTimeoutSeconds is < 300 or > 86400)
        {
            throw new CustomException("DefaultTimeoutSeconds must be between 300 and 86400.", errors: null, HttpStatusCode.BadRequest)
                .Localized<AiResources>("Ai.SandboxToolInvalid", "DefaultTimeoutSeconds");
        }

        CustomConfiguration? custom = BuildCustomConfiguration(command);
        if (string.Equals(command.ToolType, "custom", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(command.Image))
        {
            throw new CustomException("Custom sandbox tools require an image.", errors: null, HttpStatusCode.BadRequest)
                .Localized<AiResources>("Ai.SandboxToolImageRequired");
        }

        try
        {
            CreateSandboxToolResponse created = await gateway.CreateAsync(new CreateSandboxToolRequest
            {
                ToolName = command.ToolName.Trim(),
#pragma warning disable CA1308 // Tencent's API enum values are lowercase.
                ToolType = command.ToolType.Trim().ToLowerInvariant(),
#pragma warning restore CA1308
                Description = command.Description?.Trim(),
                DefaultTimeout = command.DefaultTimeoutSeconds is { } seconds
                    ? $"{seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)}s"
                    : null,
                NetworkConfiguration = new NetworkConfiguration { NetworkMode = command.NetworkMode.Trim().ToUpperInvariant() },
                RoleArn = command.RoleArn?.Trim(),
                CustomConfiguration = custom,
                Persistent = command.Persistent,
                Tags = MapTags(command.Tags),
                ClientToken = Guid.CreateVersion7().ToString("N")[..32],
            }).ConfigureAwait(false);

            return await GetRequiredAsync(created.ToolId).ConfigureAwait(false);
        }
        catch (TencentCloudSDKException exception)
        {
            throw MapException(exception);
        }
    }

    public async ValueTask<AiSandboxToolDto> UpdateAsync(
        UpdateAiSandboxToolCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        EnsureConfigured();
        ArgumentException.ThrowIfNullOrWhiteSpace(command.ToolId);
        if (command.NetworkMode is not null)
        {
            ValidateNetworkMode(command.NetworkMode);
        }

        CustomConfiguration? custom = BuildCustomConfiguration(command);
        try
        {
            await gateway.UpdateAsync(new UpdateSandboxToolRequest
            {
                ToolId = command.ToolId.Trim(),
                Description = command.Description?.Trim(),
                NetworkConfiguration = command.NetworkMode is null
                    ? null
                    : new NetworkConfiguration { NetworkMode = command.NetworkMode.Trim().ToUpperInvariant() },
                CustomConfiguration = custom,
                Tags = command.Tags is null ? null : MapTags(command.Tags),
            }).ConfigureAwait(false);
            return await GetRequiredAsync(command.ToolId).ConfigureAwait(false);
        }
        catch (TencentCloudSDKException exception)
        {
            throw MapException(exception);
        }
    }

    public async ValueTask<bool> DeleteAsync(string toolId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        ArgumentException.ThrowIfNullOrWhiteSpace(toolId);
        try
        {
            await gateway.DeleteAsync(new DeleteSandboxToolRequest { ToolId = toolId.Trim() }).ConfigureAwait(false);
            return true;
        }
        catch (TencentCloudSDKException exception)
        {
            throw MapException(exception);
        }
    }

    private async ValueTask<AiSandboxToolDto> GetRequiredAsync(string toolId)
    {
        DescribeSandboxToolListResponse response = await gateway.ListAsync(new DescribeSandboxToolListRequest
        {
            ToolIds = [toolId],
            Offset = 0,
            Limit = 1,
        }).ConfigureAwait(false);
        SandboxTool? tool = response.SandboxToolSet?.FirstOrDefault();
        if (tool is null)
        {
            throw new NotFoundException($"Sandbox tool '{toolId}' was not found.")
                .Localized<AiResources>("Ai.SandboxToolNotFound", toolId);
        }

        return Map(tool, options.Value.Sandbox.Template?.Trim() ?? string.Empty);
    }

    private void ValidateNetworkMode(string networkMode)
    {
        if (!NetworkModes.Contains(networkMode))
        {
            throw Invalid("NetworkMode");
        }

        if (string.Equals(networkMode, "PUBLIC", StringComparison.OrdinalIgnoreCase)
            && !options.Value.Sandbox.AllowPublicNetwork)
        {
            throw new CustomException(
                "Public sandbox networking is disabled. Use SANDBOX or VPC, or explicitly enable Ai:Sandbox:AllowPublicNetwork.",
                errors: null,
                HttpStatusCode.BadRequest)
                .Localized<AiResources>("Ai.SandboxPublicNetworkDisabled");
        }
    }

    private void EnsureConfigured()
    {
        AiSandboxOptions settings = options.Value.Sandbox;
        if (!string.Equals(settings.Backend, AiSandboxOptions.AgsxBackend, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(settings.SecretId)
            || string.IsNullOrWhiteSpace(settings.SecretKey))
        {
            throw new CustomException(
                "Tencent AGSX sandbox tool management is not configured.",
                errors: null,
                HttpStatusCode.ServiceUnavailable)
                .Localized<AiResources>("Ai.SandboxToolManagementNotConfigured");
        }
    }

    private static bool Matches(AiSandboxToolDto tool, ListAiSandboxToolsQuery query)
    {
        if (!string.IsNullOrWhiteSpace(query.ToolType)
            && !string.Equals(tool.ToolType, query.ToolType.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            string search = query.Search.Trim();
            return tool.ToolName.Contains(search, StringComparison.OrdinalIgnoreCase)
                || tool.ToolId.Contains(search, StringComparison.OrdinalIgnoreCase)
                || (tool.Description?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);
        }

        return true;
    }

    private static CustomConfiguration? BuildCustomConfiguration(CreateAiSandboxToolCommand command) =>
        BuildCustom(command.Image, command.ImageRegistryType, command.Command, command.Args,
            command.Environment, command.Cpu, command.Memory, command.Storage, command.Ports, command.Probe);

    private static CustomConfiguration? BuildCustomConfiguration(UpdateAiSandboxToolCommand command) =>
        BuildCustom(command.Image, command.ImageRegistryType, command.Command, command.Args,
            command.Environment, command.Cpu, command.Memory, command.Storage, command.Ports, command.Probe);

    private static CustomConfiguration? BuildCustom(
        string? image,
        string? imageRegistryType,
        string? command,
        IReadOnlyList<string>? args,
        IReadOnlyDictionary<string, string>? environment,
        string? cpu,
        string? memory,
        string? storage,
        IReadOnlyList<AiSandboxPortDto>? ports,
        AiSandboxProbeDto? probe)
    {
        bool hasArgs = args is { Count: > 0 };
        bool hasEnvironment = environment is { Count: > 0 };
        bool hasPorts = ports is { Count: > 0 };
        if (image is null && imageRegistryType is null && command is null && !hasArgs
            && !hasEnvironment && cpu is null && memory is null && storage is null && !hasPorts && probe is null)
        {
            return null;
        }

        return new CustomConfiguration
        {
            Image = image,
            ImageRegistryType = imageRegistryType,
            Command = command is null ? null : [command],
            Args = hasArgs ? args!.ToArray() : null,
            Env = hasEnvironment
                ? environment!.Select(pair => new EnvVar { Name = pair.Key, Value = pair.Value }).ToArray()
                : null,
            Ports = hasPorts
                ? ports!.Select(port => new PortConfiguration
                {
                    Name = port.Name,
                    Port = port.Port,
                    Protocol = port.Protocol.ToUpperInvariant(),
                }).ToArray()
                : null,
            Probe = probe is null ? null : new ProbeConfiguration
            {
                HttpGet = new HttpGetAction
                {
                    Path = probe.Path,
                    Port = probe.Port,
                    Scheme = probe.Scheme.ToUpperInvariant(),
                },
                ReadyTimeoutMs = probe.ReadyTimeoutMs,
                ProbeTimeoutMs = probe.ProbeTimeoutMs,
                ProbePeriodMs = probe.ProbePeriodMs,
                SuccessThreshold = probe.SuccessThreshold,
                FailureThreshold = probe.FailureThreshold,
            },
            Resources = cpu is null && memory is null && storage is null
                ? null
                : new ResourceConfiguration { CPU = cpu, Memory = memory, Storage = storage },
        };
    }

    private static AiSandboxToolDto Map(SandboxTool tool, string configuredTool)
    {
        CustomConfigurationDetail? custom = tool.CustomConfiguration;
        return new AiSandboxToolDto(
            tool.ToolId,
            tool.ToolName,
            tool.ToolType,
            tool.Status,
            tool.StatusReason,
            tool.Description,
            tool.DefaultTimeoutSeconds is { } timeout ? checked((long)timeout) : null,
            tool.NetworkConfiguration?.NetworkMode,
            custom?.Image,
            custom?.ImageRegistryType,
            custom?.Command is { Length: > 0 } command ? string.Join(' ', command) : null,
            custom?.Args ?? [],
            (custom?.Env ?? []).ToDictionary(item => item.Name, item => item.Value, StringComparer.OrdinalIgnoreCase),
            custom?.Resources?.CPU,
            custom?.Resources?.Memory,
            custom?.Resources?.Storage,
            tool.Persistent ?? false,
            tool.RoleArn,
            (custom?.Ports ?? []).Select(port => new AiSandboxPortDto(port.Name, port.Port ?? 0, port.Protocol)).ToArray(),
            MapProbe(custom?.Probe),
            (tool.Tags ?? []).ToDictionary(tag => tag.Key, tag => tag.Value, StringComparer.OrdinalIgnoreCase),
            ParseDate(tool.CreateTime),
            ParseDate(tool.UpdateTime),
            string.Equals(tool.ToolName, configuredTool, StringComparison.OrdinalIgnoreCase)
                || string.Equals(tool.ToolId, configuredTool, StringComparison.OrdinalIgnoreCase));
    }

    private static Tag[]? MapTags(IReadOnlyDictionary<string, string>? tags) =>
        tags is null ? null : tags.Select(pair => new Tag { Key = pair.Key, Value = pair.Value }).ToArray();

    private static AiSandboxProbeDto? MapProbe(ProbeConfiguration? probe) =>
        probe?.HttpGet is null ? null : new AiSandboxProbeDto(
            probe.HttpGet.Path,
            probe.HttpGet.Port ?? 0,
            probe.HttpGet.Scheme,
            probe.ReadyTimeoutMs ?? 0,
            probe.ProbeTimeoutMs ?? 0,
            probe.ProbePeriodMs ?? 0,
            probe.SuccessThreshold ?? 0,
            probe.FailureThreshold ?? 0);

    private static DateTimeOffset? ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed)
            ? parsed
            : null;

    private static CustomException Invalid(string field) =>
        new CustomException($"Sandbox tool field '{field}' has an unsupported value.", errors: null, HttpStatusCode.BadRequest)
            .Localized<AiResources>("Ai.SandboxToolInvalid", field);

    private static void ValidateToolName(string toolName)
    {
        if (string.IsNullOrWhiteSpace(toolName) || toolName.Length > 50
            || toolName.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-')))
        {
            throw Invalid("ToolName");
        }
    }

    private static Exception MapException(TencentCloudSDKException exception) => exception.ErrorCode switch
    {
        "ResourceNotFound.SandboxTool" => new NotFoundException("Sandbox tool was not found.")
            .Localized<AiResources>("Ai.SandboxToolNotFoundGeneric"),
        "ResourceInUse.SandboxTool" => new CustomException(
            "Sandbox tool is in use.", errors: null, HttpStatusCode.Conflict)
            .Localized<AiResources>("Ai.SandboxToolInUse"),
        "InvalidParameterValue.SandboxTool" => new CustomException(
            "Sandbox tool name is unavailable.", errors: null, HttpStatusCode.Conflict)
            .Localized<AiResources>("Ai.SandboxToolNameUnavailable"),
        "AuthFailure" or "AuthFailure.UnauthorizedOperation" => new CustomException(
            "Tencent AGSX rejected the management credentials.", errors: null, HttpStatusCode.ServiceUnavailable)
            .Localized<AiResources>("Ai.SandboxToolManagementNotConfigured"),
        _ => new CustomException(
            $"Tencent AGSX sandbox tool operation failed: {exception.ErrorCode}", errors: null, HttpStatusCode.BadGateway)
            .Localized<AiResources>("Ai.SandboxToolOperationFailed"),
    };
}
