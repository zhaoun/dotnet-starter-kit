using FluentValidation;
using FSH.Modules.Files.Contracts.v1.Queries;

namespace FSH.Modules.Files.Features.v1.ListFileRevisions;

public sealed class ListFileRevisionsQueryValidator : AbstractValidator<ListFileRevisionsQuery>
{
    public ListFileRevisionsQueryValidator()
    {
        RuleFor(x => x.FileAssetId).NotEmpty();
        RuleFor(x => x.PageNumber).GreaterThanOrEqualTo(1);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}
