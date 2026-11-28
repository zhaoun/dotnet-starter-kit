using Ai.Tests.Support;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxMonitoring;
using FSH.Modules.Ai.Features.v1.Ai.SandboxMonitoring;
using FSH.Modules.Ai.Services.Sandboxes.Monitoring;
using Microsoft.Extensions.Options;
using Shouldly;

namespace Ai.Tests.Features.SandboxMonitoring;

public sealed class AiSandboxMonitoringQueryHandlerTests
{
    private readonly DateTime _now = new(2026, 11, 25, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Handle_Should_Return_Stale_Unknown_When_Snapshot_Is_Missing()
    {
        // Arrange
        GetAiSandboxMonitoringQueryHandler handler = new(
            new FakeStore(),
            new FakeDeployment("test"),
            Options.Create(new AiOptions()),
            new FixedTimeProvider(_now));

        // Act
        AiSandboxMonitoringDto result = await handler.Handle(new GetAiSandboxMonitoringQuery(), CancellationToken.None);

        // Assert
        result.Configured.ShouldBeFalse();
        result.ControlPlaneState.ShouldBe("Unconfigured");
        result.Stale.ShouldBeTrue();
        result.PartialErrors.ShouldContain("snapshot-unavailable");
    }

    [Fact]
    public async Task Handle_Should_Mark_An_Old_Snapshot_Stale()
    {
        // Arrange
        FakeStore store = new();
        store.Snapshot = new AiSandboxMonitoringSnapshot(Summary(_now.AddMinutes(-10)), []);
        GetAiSandboxMonitoringQueryHandler handler = new(
            store,
            new FakeDeployment("test"),
            Options.Create(new AiOptions()),
            new FixedTimeProvider(_now));

        // Act
        AiSandboxMonitoringDto result = await handler.Handle(new GetAiSandboxMonitoringQuery(), CancellationToken.None);

        // Assert
        result.Stale.ShouldBeTrue();
    }

    [Fact]
    public async Task Handle_Should_Filter_Sort_And_Page_Instances()
    {
        // Arrange
        FakeStore store = new();
        store.Snapshot = new AiSandboxMonitoringSnapshot(Summary(_now),
        [
            Instance("a", "tenant-a", "Running"),
            Instance("b", "tenant-b", "Running"),
            Instance("c", "tenant-a", "Failed"),
        ]);
        ListAiSandboxInstancesQueryHandler handler = new(store, new FakeDeployment("test"));

        // Act
        var result = await handler.Handle(new ListAiSandboxInstancesQuery
        {
            TenantId = "tenant-a",
            Status = "Running",
            PageNumber = 1,
            PageSize = 1,
        }, CancellationToken.None);

        // Assert
        result.TotalCount.ShouldBe(1);
        result.Items.ShouldHaveSingleItem().InstanceId.ShouldBe("a");
    }

    [Fact]
    public void Validate_Should_Reject_Out_Of_Range_Pagination()
    {
        // Arrange
        ListAiSandboxInstancesQueryValidator validator = new();

        // Act
        var result = validator.Validate(new ListAiSandboxInstancesQuery { PageNumber = 0, PageSize = 101 });

        // Assert
        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(ListAiSandboxInstancesQuery.PageNumber));
        result.Errors.ShouldContain(e => e.PropertyName == nameof(ListAiSandboxInstancesQuery.PageSize));
    }

    private static AiSandboxMonitoringDto Summary(DateTime observedAtUtc) => new(
        true,
        "agsx",
        "sandbox.test",
        "https://api.sandbox.test",
        "base",
        "Reachable",
        "Supported",
        new AiSandboxQuotaDto(50, 20, 3, 0),
        new AiSandboxMonitoringCountsDto(3, 3, 0, 0, 0, 0, 0),
        [],
        [],
        observedAtUtc,
        false);

    private AiSandboxInstanceDto Instance(string id, string tenantId, string status) => new(
        id,
        tenantId,
        Guid.CreateVersion7(),
        Guid.CreateVersion7(),
        "agsx",
        "base",
        status,
        "Active",
        "Matched",
        _now,
        _now.AddMinutes(30),
        _now,
        1,
        1,
        0,
        10,
        0);

    private sealed class FakeDeployment(string id) : IAiSandboxDeploymentIdentity
    {
        public string Id => id;
    }

    private sealed class FakeStore : IAiSandboxMonitoringStore
    {
        public AiSandboxMonitoringSnapshot? Snapshot { get; set; }

        public ValueTask<AiSandboxMonitoringSnapshot?> GetAsync(
            string deploymentId,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(Snapshot);

        public ValueTask SetAsync(
            string deploymentId,
            AiSandboxMonitoringSnapshot snapshot,
            CancellationToken cancellationToken = default)
        {
            Snapshot = snapshot;
            return ValueTask.CompletedTask;
        }

        public ValueTask<AiSandboxJobHeartbeat?> GetHeartbeatAsync(
            string deploymentId,
            string jobName,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<AiSandboxJobHeartbeat?>(null);

        public ValueTask SetHeartbeatAsync(
            string deploymentId,
            AiSandboxJobHeartbeat heartbeat,
            CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;
    }
}
