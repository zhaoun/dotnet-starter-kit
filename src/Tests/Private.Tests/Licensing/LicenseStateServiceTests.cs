using FSH.Modules.Private.Licensing;
using FSH.Modules.Private.Licensing.Contracts.Dtos;
using Shouldly;
using Xunit;

namespace Private.Tests.Licensing;

/// <summary>
/// The product rule the license gate exists to encode, tested where the decision is actually made:
/// a hard expiry narrows verbs, it never locks data away, and the two commercial dates narrow nothing.
/// </summary>
public sealed class LicenseStateServiceTests
{
    private static readonly DateTime VerifiedUtc = new(2030, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(LicenseState.Missing)]
    [InlineData(LicenseState.WrongDeployment)]
    [InlineData(LicenseState.InvalidSignature)]
    [InlineData(LicenseState.UnknownKey)]
    [InlineData(LicenseState.Malformed)]
    public void UnusableDocuments_Should_BeBlockedButNeverReadOnly(LicenseState state)
    {
        // An inauthentic document is a 403 with a reason, not a read-only installation: the operator has
        // to be able to import the right file, and nothing they already own may become unreachable.
        var info = Decide(state);

        info.IsBlocked.ShouldBeTrue();
        info.IsReadOnly.ShouldBeFalse();
    }

    [Theory]
    [InlineData(LicenseState.Valid, false, false)]
    [InlineData(LicenseState.NotYetValid, false, false)]
    [InlineData(LicenseState.HardExpired, false, true)]
    public void AuthenticDocuments_Should_OnlyNarrowVerbsOnHardExpiry(
        LicenseState state, bool expectedBlocked, bool expectedReadOnly)
    {
        var info = Decide(state);

        info.IsBlocked.ShouldBe(expectedBlocked);
        info.IsReadOnly.ShouldBe(expectedReadOnly);
    }

    // Three verbs, not eight: the rule is a three-item allowlist, so PUT/PATCH/DELETE all exercise the
    // same "not in the list" branch as POST. TRACE is kept because it is deliberately excluded rather
    // than merely absent — it is not a read of the customer's own data.
    [Theory]
    [InlineData("GET", true)]
    [InlineData("POST", false)]
    [InlineData("TRACE", false)]
    public void ReadOnly_Should_AllowIdempotentReadsOnly(string method, bool allowed)
    {
        var info = Decide(LicenseState.HardExpired);

        info.IsReadOnly.ShouldBeTrue();
        info.MethodAllowedWhileReadOnly(method).ShouldBe(allowed);
    }

    [Fact]
    public void ValidLicense_Should_AllowEveryMethod()
    {
        var info = Decide(LicenseState.Valid);

        info.IsBlocked.ShouldBeFalse();
        info.IsReadOnly.ShouldBeFalse();
        info.MethodAllowedWhileReadOnly("DELETE").ShouldBeTrue();
    }

    [Fact]
    public void LapsedSupportAndUpdateTerms_Should_BeReportedAndEnforceNothing()
    {
        // now = 2030-06-01 and both entitlement dates in 2029: reported, but the installation keeps working.
        var info = Decide(
            LicenseState.Valid,
            supportEndsUtc: new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            updatesEndsUtc: new DateTime(2029, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        info.HasSupportExpired.ShouldBeTrue();
        info.HasUpdatesExpired.ShouldBeTrue();
        info.IsBlocked.ShouldBeFalse();
        info.IsReadOnly.ShouldBeFalse();
    }

    private static LicenseStateInfo Decide(
        LicenseState state,
        DateTime? supportEndsUtc = null,
        DateTime? updatesEndsUtc = null)
    {
        var payload = new LicensePayload(
            "lic-1",
            "deployment-1",
            "enterprise",
            ["identity"],
            5,
            new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            NotBeforeUtc: null,
            HardExpiresUtc: null,
            supportEndsUtc ?? new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            updatesEndsUtc ?? new DateTime(2031, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var snapshot = new LicenseSnapshot(
            "deployment-1",
            new LicenseVerificationResult(state, "test-reason", payload, "test-key"),
            VerifiedUtc,
            DocumentText: null,
            DateTime.MinValue);

        var service = new LicenseStateService(new FakeStore(snapshot), new FixedTimeProvider(VerifiedUtc));

        // AsTask() rather than the ValueTask directly: the fake store always completes synchronously, so
        // this cannot deadlock, and CA2012 is right that a ValueTask should not be blocked on in general.
        return service.GetAsync().AsTask().GetAwaiter().GetResult();
    }

    private sealed class FakeStore(LicenseSnapshot snapshot) : ILicenseStore
    {
        public ValueTask<string> GetDeploymentIdAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(snapshot.DeploymentId);

        public ValueTask<LicenseSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(snapshot);

        public ValueTask<LicenseImportOutcome> ImportAsync(string document, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new LicenseImportOutcome(Accepted: false, snapshot, "not-used"));
    }

    private sealed class FixedTimeProvider(DateTime instant) : TimeProvider
    {
        private readonly DateTime _instant = instant;

        public override DateTimeOffset GetUtcNow() => new(_instant, TimeSpan.Zero);
    }
}
