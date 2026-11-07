using FSH.Modules.Private.Licensing.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Private.Licensing.Contracts.v1.GetLicenseStatus;

/// <summary>
/// Reads the license currently installed on this deployment, verified against the public keys
/// compiled into the assembly. Never contacts the vendor — there is nothing to contact.
/// </summary>
public sealed record GetLicenseStatusQuery : IQuery<LicenseStatusDto>;
