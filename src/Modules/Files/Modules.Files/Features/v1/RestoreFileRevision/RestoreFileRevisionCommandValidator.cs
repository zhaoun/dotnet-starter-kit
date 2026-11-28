using FluentValidation;
using FSH.Modules.Files.Contracts.v1.Commands;

namespace FSH.Modules.Files.Features.v1.RestoreFileRevision;

public sealed class RestoreFileRevisionCommandValidator : AbstractValidator<RestoreFileRevisionCommand>
{
    public RestoreFileRevisionCommandValidator()
    {
        RuleFor(x => x.FileAssetId).NotEmpty();
        RuleFor(x => x.RevisionId).NotEmpty();
        RuleFor(x => x.Note).MaximumLength(500);
    }
}
