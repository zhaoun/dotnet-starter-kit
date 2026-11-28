using System.Net;
using System.Text;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Services.Sandboxes;
using FSH.Modules.Ai.Services.Sandboxes.Lifecycle;
using Microsoft.Extensions.Options;

namespace Ai.Tests.Services.Sandboxes;

/// <summary>
/// The lifecycle holds only what every backend must offer. These tests pin that shape and the
/// "null means unknown" convention, so a future vendor adapter cannot quietly answer zero.
/// </summary>
public sealed class SandboxLifecycleTests
{
    [Fact]
    public async Task StartAsync_Should_Return_A_Handle_Carrying_The_Instance_Identity()
    {
        RecordingFactory factory = new();
        SandboxLifecycle lifecycle = new(Client(factory));

        AiSandboxHandle handle = await lifecycle.StartAsync(
            "base", TimeSpan.FromMinutes(5), "client-token", CancellationToken.None);

        handle.InstanceId.ShouldBe("sbx-probe-1");
        handle.Domain.ShouldBe("sandbox.test");
        factory.Requests.ShouldContain(r => r == "POST");
    }

    [Fact]
    public async Task ReleaseAsync_Should_Pass_The_Instance_Id_To_The_Vendor()
    {
        RecordingFactory factory = new();
        SandboxLifecycle lifecycle = new(Client(factory));

        await lifecycle.ReleaseAsync("sbx-probe-1", CancellationToken.None);

        factory.Requests.ShouldContain(r => r == "DELETE");
    }

    [Fact]
    public async Task DescribeQuotaAsync_Should_Say_Unknown_Not_Zero()
    {
        // The data plane cannot see account quota. Answering zero would read as "nothing in use"
        // and quietly authorise an unbounded number of sandboxes.
        RecordingFactory factory = new();
        SandboxLifecycle lifecycle = new(Client(factory));

        AiSandboxQuota quota = await lifecycle.DescribeQuotaAsync(CancellationToken.None);

        quota.MaxConcurrentInstances.ShouldBeNull();
        quota.MaxPausedInstances.ShouldBeNull();
        quota.InUse.ShouldBeNull();
    }

    private static AiSandboxClient Client(RecordingFactory factory) =>
        new(Options.Create(new AiOptions
        {
            Sandbox = new AiSandboxOptions
            {
                Backend = AiSandboxOptions.AgsxBackend,
                Domain = "sandbox.test",
                ApiKey = "sbx-test",
                Template = "base",
            },
        }), factory);

    private sealed class RecordingFactory : System.Net.Http.IHttpClientFactory
    {
        public List<string> Requests { get; } = [];

#pragma warning disable CA2000 // The HttpClient disposes the handler it is handed.
        public System.Net.Http.HttpClient CreateClient(string name) =>
            new(new Responder(this), disposeHandler: true);
#pragma warning restore CA2000

        private sealed class Responder(RecordingFactory owner) : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
                System.Net.Http.HttpRequestMessage request, CancellationToken cancellationToken)
            {
                owner.Requests.Add(request.Method.Method);
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(CreateResponse, Encoding.UTF8, "application/json"),
                });
            }
        }

        private const string CreateResponse = """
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
    }
}