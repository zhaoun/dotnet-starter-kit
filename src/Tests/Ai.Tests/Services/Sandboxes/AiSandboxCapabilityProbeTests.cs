using System.Net;
using System.Text;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Services.Sandboxes;
using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace Ai.Tests.Services.Sandboxes;

/// <summary>
/// The probe exists so a backend switch shows its differences up front. These tests pin that the
/// diagnosis is specific enough to act on — "it failed" is not the product.
/// </summary>
public sealed class AiSandboxCapabilityProbeTests
{
    [Fact]
    public async Task RunAsync_Should_Say_Nothing_Is_Configured_When_The_Section_Is_Empty()
    {
        AiSandboxCapabilityProbe probe = Probe(new AiOptions(), _ => "{}");

        AiSandboxProbeResult result = await probe.RunAsync(CancellationToken.None);

        result.Status.ShouldBe(AiSandboxProbeStatus.Unreachable);
        result.Diagnostics.Single().ShouldContain("No sandbox is configured");
    }

    [Fact]
    public async Task RunAsync_Should_Report_Rejected_When_The_Vendor_Invalidates_The_Key()
    {
        AiSandboxCapabilityProbe probe = Probe(
            Configured(), _ => "{}", HttpStatusCode.Unauthorized);

        AiSandboxProbeResult result = await probe.RunAsync(CancellationToken.None);

        result.Status.ShouldBe(AiSandboxProbeStatus.Rejected);
        result.Diagnostics.Single().ShouldContain("401");
    }

    [Fact]
    public async Task RunAsync_Should_Report_Unreachable_When_The_Control_Plane_Never_Answers()
    {
        AiSandboxCapabilityProbe probe = new(
            new AiSandboxClient(Options.Create(Configured()), new FailingFactory()),
            Lifecycle(new AiSandboxQuota(null, null, null, null)),
            Options.Create(Configured()));

        AiSandboxProbeResult result = await probe.RunAsync(CancellationToken.None);

        result.Status.ShouldBe(AiSandboxProbeStatus.Unreachable);
        result.Diagnostics.Single().ShouldContain("could not be reached");
    }

    [Fact]
    public async Task RunAsync_Should_Clean_Up_And_List_What_It_Could_Not_Observe()
    {
        // A successful probe still has to say which capabilities it could not see. Silence there is
        // how "we assumed it works" gets into an operator's decision.
        RecordingFactory factory = new(_ => CreateResponse(), HttpStatusCode.OK);
        AiOptions options = Configured();
        AiSandboxCapabilityProbe probe = new(
            new AiSandboxClient(Options.Create(options), factory),
            Lifecycle(new AiSandboxQuota(null, null, null, null)),
            Options.Create(options));

        AiSandboxProbeResult result = await probe.RunAsync(CancellationToken.None);

        result.Status.ShouldBe(AiSandboxProbeStatus.Ready);
        result.Diagnostics.ShouldContain(d => d.Contains("Created sandbox sbx-probe-1"));
        result.Declared.Pause.ShouldBe(AiSandboxSupport.Supported);
        result.Gaps.ShouldContain(g => g.Capability == "Pause" && g.Observed == AiSandboxSupport.Unknown);

        // The sandbox is released, not left running on someone's bill.
        factory.Requests.ShouldContain(r => r == "DELETE");
    }

    private static AiOptions Configured() => new()
    {
        Sandbox = new AiSandboxOptions
        {
            Backend = AiSandboxOptions.AgsxBackend,
            Domain = "sandbox.test",
            ApiKey = "sbx-test",
            Template = "base",
        },
    };

    private static AiSandboxCapabilityProbe Probe(AiOptions options, Func<string, string> body,
        HttpStatusCode status = HttpStatusCode.OK)
    {
        RecordingFactory factory = new(body, status);
        return new AiSandboxCapabilityProbe(
            new AiSandboxClient(Options.Create(options), factory),
            Lifecycle(new AiSandboxQuota(null, null, null, null)),
            Options.Create(options));
    }

    private static IAiSandboxLifecycle Lifecycle(AiSandboxQuota quota)
    {
        IAiSandboxLifecycle lifecycle = Substitute.For<IAiSandboxLifecycle>();
        lifecycle.DescribeQuotaAsync(Arg.Any<CancellationToken>()).Returns(Task.FromResult(quota));
        return lifecycle;
    }

    [Fact]
    public async Task RunAsync_Should_Report_The_Ceilings_That_Exist()
    {
        // The lease gate can only be as good as these numbers: an operator who cannot see them
        // cannot tell "we are at the cap" from "nothing is enforcing".
        AiOptions options = Configured();
        AiSandboxCapabilityProbe probe = new(
            new AiSandboxClient(Options.Create(options), new RecordingFactory(_ => CreateResponse(), HttpStatusCode.OK)),
            Lifecycle(new AiSandboxQuota(5, 2, 3, 1)),
            Options.Create(options));

        AiSandboxProbeResult result = await probe.RunAsync(CancellationToken.None);

        result.Diagnostics.ShouldContain(d => d.Contains("Concurrent sandboxes: 3 in use of 5"));
        result.Diagnostics.ShouldContain(d => d.Contains("Paused sandboxes: 1 in use of 2"));
    }

    [Fact]
    public async Task RunAsync_Should_Say_Which_Ceiling_The_Vendor_Does_Not_Publish()
    {
        // Not published is not unlimited — it leaves the gate with nothing to enforce, which the
        // operator should learn here rather than from a bill.
        AiOptions options = Configured();
        AiSandboxCapabilityProbe probe = new(
            new AiSandboxClient(Options.Create(options), new RecordingFactory(_ => CreateResponse(), HttpStatusCode.OK)),
            Lifecycle(new AiSandboxQuota(null, null, null, null)),
            Options.Create(options));

        AiSandboxProbeResult result = await probe.RunAsync(CancellationToken.None);

        result.Diagnostics.ShouldContain(d => d.Contains("no concurrent-sandbox ceiling"));
        result.Diagnostics.ShouldContain(d => d.Contains("bounded by the retention window only"));
    }

    private static string CreateResponse() => """
    {
      "templateID": "base",
      "sandboxID": "sbx-probe-1",
      "clientID": "client-1",
      "alias": "base",
      "startedAt": "2026-11-12T00:00:00Z",
      "endAt": "2026-11-12T00:05:00Z",
      "envdVersion": "0.2.0",
      "domain": "sandbox.test",
      "cpuCount": 2,
      "memoryMB": 1024,
      "diskSizeMB": 1024
    }
    """;

    private sealed class FailingFactory : System.Net.Http.IHttpClientFactory
    {
#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public System.Net.Http.HttpClient CreateClient(string name) =>
            new(new ThrowingHandler(), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class ThrowingHandler : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken) =>
                throw new System.Net.Http.HttpRequestException("no route to host");
        }
    }

    private sealed class RecordingFactory(Func<string, string> body, HttpStatusCode status)
        : System.Net.Http.IHttpClientFactory
    {
        public List<string> Requests { get; } = [];

#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public System.Net.Http.HttpClient CreateClient(string name) =>
            new(new Recorder(this, body, status), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class Recorder(
            RecordingFactory owner,
            Func<string, string> body,
            HttpStatusCode status) : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
            {
                owner.Requests.Add(request.Method.Method);
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(status)
                {
                    Content = new StringContent(body(request.Method.Method), Encoding.UTF8, "application/json"),
                });
            }
        }
    }
}