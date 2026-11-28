using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Ai.Services.Sandboxes.Monitoring;

public interface IAiSandboxDeploymentIdentity
{
    string Id { get; }
}

public sealed class AiSandboxDeploymentIdentity(
    IConfiguration configuration,
    IHostEnvironment environment,
    IOptions<AiOptions> options) : IAiSandboxDeploymentIdentity
{
    public string Id { get; } = Resolve(configuration, environment, options.Value.Sandbox);

    private static string Resolve(
        IConfiguration configuration,
        IHostEnvironment environment,
        AiSandboxOptions sandbox)
    {
        string? configured = configuration["Ai:Sandbox:Monitoring:DeploymentId"];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            return configured.Trim();
        }

        string backend = string.IsNullOrWhiteSpace(sandbox.Backend) ? "none" : sandbox.Backend.Trim();
        return $"{environment.ApplicationName}:{backend}:{sandbox.Region}";
    }
}
