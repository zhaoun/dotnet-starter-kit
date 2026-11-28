using FluentValidation;
using FSH.Modules.Private.Licensing.Contracts.v1.ImportLicense;
using FSH.Modules.Private.Licensing.Localization;
using Microsoft.Extensions.Localization;

namespace FSH.Modules.Private.Licensing.Features.v1.ImportLicense;

/// <summary>
/// Shape checks only. The validator never parses or verifies the document — that is
/// <c>LicenseVerifier</c>'s job, and duplicating a JSON parse here would let the two disagree about what
/// "malformed" means. It exists to reject the obvious junk (empty body, a stray HTML error page pasted
/// in, an oversized upload) before anything touches the filesystem.
/// </summary>
public sealed class ImportLicenseCommandValidator : AbstractValidator<ImportLicenseCommand>
{
    /// <summary>Generous upper bound for a signed document; a real one is a few hundred bytes.</summary>
    public const int MaxDocumentLength = 65_536;

    public ImportLicenseCommandValidator(IStringLocalizer<LicensingResources> localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);

        RuleFor(x => x.Document)
            .NotEmpty()
            .WithMessage(_ => localizer["Validation.LicenseDocumentRequired"]);

        RuleFor(x => x.Document)
            .MaximumLength(MaxDocumentLength)
            .WithMessage(_ => localizer["Validation.LicenseDocumentTooLarge"]);

        RuleFor(x => x.Document)
            .Must(static x => !string.IsNullOrWhiteSpace(x)
                && x.TrimStart().StartsWith('{', StringComparison.Ordinal))
            .WithMessage(_ => localizer["Validation.LicenseDocumentNotJson"]);
    }
}
