namespace FSH.Modules.Private.Licensing.Contracts.Dtos;

/// <summary>
/// The stable installation identifier. The operator reads this out of a fresh installation and sends
/// it to the vendor, who binds the signed document to exactly this value.
/// </summary>
/// <param name="DeploymentId">Lower-case GUID string written once into the data directory and never rewritten.</param>
/// <param name="State">License state for this deployment right now, so the operator sees whether the id they are
/// about to send is already covered by an installed document.</param>
public sealed record DeploymentIdDto(string DeploymentId, LicenseState State);
