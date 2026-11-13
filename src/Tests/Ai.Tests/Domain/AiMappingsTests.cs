using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Domain;

namespace Ai.Tests.Domain;

/// <summary>
/// The read-side promise about file work: what the client is told before it asks for a file
/// operation. A parked sandbox has to say so — "cold" would promise a build that is not what
/// happens, and "ready" would promise no wait at all.
/// </summary>
public sealed class AiMappingsTests
{
    [Theory]
    [InlineData(AiLeaseStatus.Pending, AiSandboxRuntimeStatus.Cold)]
    [InlineData(AiLeaseStatus.Active, AiSandboxRuntimeStatus.Ready)]
    [InlineData(AiLeaseStatus.Suspended, AiSandboxRuntimeStatus.Suspended)]
    [InlineData(AiLeaseStatus.Expired, AiSandboxRuntimeStatus.Cold)]
    [InlineData(AiLeaseStatus.Released, AiSandboxRuntimeStatus.Cold)]
    public void A_Configured_Sandbox_Should_Report_What_Its_Lease_Can_Promise(
        AiLeaseStatus leaseStatus, AiSandboxRuntimeStatus expected)
    {
        AiMappings.SandboxStatus(configured: true, leaseStatus).ShouldBe(expected);
    }

    [Theory]
    [InlineData(AiLeaseStatus.Active)]
    [InlineData(AiLeaseStatus.Suspended)]
    public void An_Unconfigured_Sandbox_Should_Report_Off_Whatever_The_Lease_Says(AiLeaseStatus leaseStatus)
    {
        AiMappings.SandboxStatus(configured: false, leaseStatus).ShouldBe(AiSandboxRuntimeStatus.Off);
    }
}
