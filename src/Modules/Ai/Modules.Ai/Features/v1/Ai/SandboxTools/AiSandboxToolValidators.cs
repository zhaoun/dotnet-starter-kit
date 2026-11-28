using FluentValidation;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxTools;

namespace FSH.Modules.Ai.Features.v1.Ai.SandboxTools;

public sealed class ListAiSandboxToolsQueryValidator : AbstractValidator<ListAiSandboxToolsQuery>
{
    public ListAiSandboxToolsQueryValidator()
    {
        RuleFor(x => x.PageNumber).GreaterThan(0);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Search).MaximumLength(100);
        RuleFor(x => x.ToolType).MaximumLength(50);
        RuleFor(x => x.Sort).MaximumLength(50);
    }
}

public sealed class CreateAiSandboxToolCommandValidator : AbstractValidator<CreateAiSandboxToolCommand>
{
    public CreateAiSandboxToolCommandValidator()
    {
        RuleFor(x => x.ToolName).NotEmpty().MaximumLength(50)
            .Matches("^[A-Za-z0-9_-]+$").WithMessage("ToolName may contain only letters, numbers, underscores and hyphens.");
        RuleFor(x => x.ToolType).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Description).MaximumLength(200);
        RuleFor(x => x.DefaultTimeoutSeconds).InclusiveBetween(300, 86400);
        RuleFor(x => x.NetworkMode).NotEmpty().MaximumLength(20);
        RuleFor(x => x.Image).MaximumLength(500);
        RuleFor(x => x.ImageRegistryType).MaximumLength(30);
        RuleFor(x => x.Command).MaximumLength(500);
        RuleFor(x => x.Args).Must(x => x is null || x.Count <= 100)
            .WithMessage("Args may contain at most 100 entries.");
        RuleFor(x => x.Environment).Must(AiSandboxToolValidation.ValidEnvironment)
            .WithMessage("Environment may contain at most 100 valid entries.");
        RuleFor(x => x.Cpu).MaximumLength(20);
        RuleFor(x => x.Memory).MaximumLength(20);
        RuleFor(x => x.Storage).MaximumLength(20);
        RuleFor(x => x.RoleArn).MaximumLength(256);
        RuleFor(x => x.Ports).Must(AiSandboxToolValidation.ValidPorts)
            .WithMessage("Ports may contain at most 20 valid entries.");
        RuleFor(x => x.Probe).Must(AiSandboxToolValidation.ValidProbe)
            .WithMessage("Probe settings are outside the supported ranges.");
        RuleFor(x => x.Tags).Must(AiSandboxToolValidation.ValidTags)
            .WithMessage("Tags may contain at most 20 valid entries.");
        RuleFor(x => x).Must(x => !AiSandboxToolValidation.RequiresRoleArn(x.ToolType, x.ImageRegistryType) || !string.IsNullOrWhiteSpace(x.RoleArn))
            .WithMessage("RoleArn is required for personal or enterprise registry images.");
        RuleFor(x => x).Must(x => !string.Equals(x.ToolType, "custom", StringComparison.OrdinalIgnoreCase) || x.Probe is not null)
            .WithMessage("Custom sandbox tools require a health probe.");
    }
}

public sealed class UpdateAiSandboxToolCommandValidator : AbstractValidator<UpdateAiSandboxToolCommand>
{
    public UpdateAiSandboxToolCommandValidator()
    {
        RuleFor(x => x.ToolId).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Description).MaximumLength(200);
        RuleFor(x => x.NetworkMode).MaximumLength(20);
        RuleFor(x => x.Image).MaximumLength(500);
        RuleFor(x => x.ImageRegistryType).MaximumLength(30);
        RuleFor(x => x.Command).MaximumLength(500);
        RuleFor(x => x.Args).Must(x => x is null || x.Count <= 100)
            .WithMessage("Args may contain at most 100 entries.");
        RuleFor(x => x.Environment).Must(AiSandboxToolValidation.ValidEnvironment)
            .WithMessage("Environment may contain at most 100 valid entries.");
        RuleFor(x => x.Cpu).MaximumLength(20);
        RuleFor(x => x.Memory).MaximumLength(20);
        RuleFor(x => x.Storage).MaximumLength(20);
        RuleFor(x => x.Ports).Must(AiSandboxToolValidation.ValidPorts)
            .WithMessage("Ports may contain at most 20 valid entries.");
        RuleFor(x => x.Probe).Must(AiSandboxToolValidation.ValidProbe)
            .WithMessage("Probe settings are outside the supported ranges.");
        RuleFor(x => x.Tags).Must(AiSandboxToolValidation.ValidTags)
            .WithMessage("Tags may contain at most 20 valid entries.");
    }
}

public sealed class DeleteAiSandboxToolCommandValidator : AbstractValidator<DeleteAiSandboxToolCommand>
{
    public DeleteAiSandboxToolCommandValidator()
    {
        RuleFor(x => x.ToolId).NotEmpty().MaximumLength(100);
    }
}

internal static class AiSandboxToolValidation
{
    public static bool RequiresRoleArn(string toolType, string? registryType) =>
        string.Equals(toolType, "custom", StringComparison.OrdinalIgnoreCase)
        && (string.Equals(registryType, "personal", StringComparison.OrdinalIgnoreCase)
            || string.Equals(registryType, "enterprise", StringComparison.OrdinalIgnoreCase));

    public static bool ValidEnvironment(IReadOnlyDictionary<string, string>? environment) =>
        environment is null || (environment.Count <= 100
            && environment.All(pair => !string.IsNullOrWhiteSpace(pair.Key) && pair.Key.Length <= 128 && pair.Value is not null));

    public static bool ValidPorts(IReadOnlyList<AiSandboxPortDto>? ports) =>
        ports is null || (ports.Count <= 20
            && ports.All(port => !string.IsNullOrWhiteSpace(port.Name) && port.Name.Length <= 50
                && port.Port is >= 1 and <= 65535
                && (string.Equals(port.Protocol, "TCP", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(port.Protocol, "UDP", StringComparison.OrdinalIgnoreCase))));

    public static bool ValidProbe(AiSandboxProbeDto? probe) =>
        probe is null || (!string.IsNullOrWhiteSpace(probe.Path) && probe.Path.Length <= 200
            && probe.Port is >= 1 and <= 65535
            && (string.Equals(probe.Scheme, "HTTP", StringComparison.OrdinalIgnoreCase)
                || string.Equals(probe.Scheme, "HTTPS", StringComparison.OrdinalIgnoreCase))
            && probe.ReadyTimeoutMs is >= 1000 and <= 30000
            && probe.ProbeTimeoutMs is >= 100 and <= 30000
            && probe.ProbePeriodMs is >= 100 and <= 30000
            && probe.SuccessThreshold == 1
            && probe.FailureThreshold is >= 1 and <= 100);

    public static bool ValidTags(IReadOnlyDictionary<string, string>? tags) =>
        tags is null || (tags.Count <= 20
            && tags.All(pair => !string.IsNullOrWhiteSpace(pair.Key) && pair.Key.Length <= 64 && pair.Value is not null));
}
