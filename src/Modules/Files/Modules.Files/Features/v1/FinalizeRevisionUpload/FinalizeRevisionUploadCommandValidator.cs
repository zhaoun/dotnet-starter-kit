using FluentValidation;
using FSH.Modules.Files.Contracts.v1.Commands;

namespace FSH.Modules.Files.Features.v1.FinalizeRevisionUpload;

public sealed class FinalizeRevisionUploadCommandValidator : AbstractValidator<FinalizeRevisionUploadCommand>
{
    public FinalizeRevisionUploadCommandValidator()
    {
        RuleFor(x => x.FileAssetId).NotEmpty();
        RuleFor(x => x.RevisionId).NotEmpty();
    }
}
