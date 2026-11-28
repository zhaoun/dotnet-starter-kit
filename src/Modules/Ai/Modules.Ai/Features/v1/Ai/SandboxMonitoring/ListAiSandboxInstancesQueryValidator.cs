using FluentValidation;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxMonitoring;

namespace FSH.Modules.Ai.Features.v1.Ai.SandboxMonitoring;

public sealed class ListAiSandboxInstancesQueryValidator : AbstractValidator<ListAiSandboxInstancesQuery>
{
    public const int MaxPageSize = 100;

    public ListAiSandboxInstancesQueryValidator()
    {
        RuleFor(x => x.PageNumber).GreaterThan(0);
        RuleFor(x => x.PageSize).InclusiveBetween(1, MaxPageSize);
        RuleFor(x => x.Status).MaximumLength(50);
        RuleFor(x => x.TenantId).MaximumLength(100);
        RuleFor(x => x.SortBy).MaximumLength(50);
        RuleFor(x => x.SortDir).MaximumLength(10);
    }
}
