using FluentValidation;
using FSH.Modules.Files.Contracts.v1.Commands;

namespace FSH.Modules.Files.Features.v1.RequestRevisionUploadUrl;

public sealed class RequestRevisionUploadUrlCommandValidator : AbstractValidator<RequestRevisionUploadUrlCommand>
{
    public RequestRevisionUploadUrlCommandValidator()
    {
        RuleFor(x => x.FileAssetId).NotEmpty();
        RuleFor(x => x.FileName).NotEmpty().MaximumLength(260);
        RuleFor(x => x.ContentType).NotEmpty().MaximumLength(128);
        RuleFor(x => x.SizeBytes).GreaterThan(0);
        RuleFor(x => x.Category).NotEmpty();
        RuleFor(x => x.Note).MaximumLength(500);
    }
}
