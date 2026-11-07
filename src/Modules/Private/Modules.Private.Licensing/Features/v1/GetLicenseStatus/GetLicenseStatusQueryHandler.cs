using FSH.Modules.Private.Licensing.Contracts.Dtos;
using FSH.Modules.Private.Licensing.Contracts.v1.GetLicenseStatus;
using Mediator;

namespace FSH.Modules.Private.Licensing.Features.v1.GetLicenseStatus;

/// <summary>
/// Reads the license installed on this deployment. No database, no network: it reports the file-backed
/// snapshot the enforcement gate is applying right now.
/// </summary>
public sealed class GetLicenseStatusQueryHandler(ILicenseStateService stateService)
    : IQueryHandler<GetLicenseStatusQuery, LicenseStatusDto>
{
    public async ValueTask<LicenseStatusDto> Handle(
        GetLicenseStatusQuery query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var info = await stateService.GetAsync(cancellationToken).ConfigureAwait(false);
        return LicenseStatusMapper.ToDto(info);
    }
}
