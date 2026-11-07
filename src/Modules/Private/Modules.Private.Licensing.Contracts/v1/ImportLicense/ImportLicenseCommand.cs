using FSH.Modules.Private.Licensing.Contracts.Dtos;
using Mediator;

namespace FSH.Modules.Private.Licensing.Contracts.v1.ImportLicense;

/// <summary>
/// Installs a vendor-signed license document on this deployment.
/// <paramref name="Document"/> is the complete signed JSON document (payload + keyId + alg +
/// signature), exactly as delivered — the module never re-signs, re-orders or pretty-prints it.
/// The document is verified before anything is written: a bad signature, an unknown <c>keyId</c> or a
/// document bound to another <c>deploymentId</c> leaves the previously installed license untouched.
/// </summary>
public sealed record ImportLicenseCommand(string Document) : ICommand<LicenseStatusDto>;
