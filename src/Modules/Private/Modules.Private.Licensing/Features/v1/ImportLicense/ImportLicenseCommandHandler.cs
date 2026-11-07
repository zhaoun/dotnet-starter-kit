using FSH.Framework.Core.Exceptions;
using FSH.Modules.Private.Licensing.Contracts.Dtos;
using FSH.Modules.Private.Licensing.Contracts.v1.ImportLicense;
using FSH.Modules.Private.Licensing.Localization;
using Mediator;
using System.Net;

namespace FSH.Modules.Private.Licensing.Features.v1.ImportLicense;

/// <summary>
/// Installs a vendor-signed license document. Verification happens inside the store and is all-or-
/// nothing: an authentic document replaces the stored one atomically, anything else leaves the current
/// license exactly where it was and reports why in the response body.
/// </summary>
public sealed class ImportLicenseCommandHandler(
    ILicenseStore store,
    ILicenseStateService stateService)
    : ICommandHandler<ImportLicenseCommand, LicenseStatusDto>
{
    public async ValueTask<LicenseStatusDto> Handle(
        ImportLicenseCommand command,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var outcome = await store.ImportAsync(command.Document, cancellationToken).ConfigureAwait(false);

        if (!outcome.Accepted)
        {
            // 400 rather than 403: the caller is not permission-denied, the document they handed over is
            // not acceptable, and the license that was already installed keeps serving requests.
            throw new CustomException(
                $"License document rejected ({outcome.RejectionReason}). The installed license was left unchanged.",
                [outcome.RejectionReason ?? "rejected"],
                HttpStatusCode.BadRequest)
                .Localized<LicensingResources>("Licensing.ImportRejected", outcome.RejectionReason ?? "rejected");
        }

        // Re-read the decision rather than re-deriving it here, so the payload this call returns is
        // produced by exactly the same rule as GET /licensing.
        var info = await stateService.GetAsync(cancellationToken).ConfigureAwait(false);
        return LicenseStatusMapper.ToDto(info);
    }
}
