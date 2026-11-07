using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FSH.Modules.Identity.Authorization;

/// <summary>
/// Fail-fast guard for <see cref="IIdentitySeedPolicy"/>: the composition root that loads Identity
/// must register exactly one edition's seed policy, and there is no default inside the module.
/// Running it at startup (rather than trusting the first DI resolution) keeps the message about the
/// decision that is actually missing instead of the type that happened to need it, and it fires on
/// every host equally — the API, the DbMigrator, and a test host.
/// </summary>
/// <remarks>
/// A plain <see cref="IHostedService"/> and not a <see cref="BackgroundService"/>, on purpose: the
/// DbMigrator strips <c>BackgroundService</c> registrations before it starts (they would poll tables
/// that its own first steps have not created yet) while keeping the startup validators. There is
/// nothing to run in the background here — one resolution check, then done.
/// </remarks>
internal sealed class IdentitySeedPolicyStartupValidator(IServiceScopeFactory scopeFactory) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        using IServiceScope scope = scopeFactory.CreateScope();
        if (scope.ServiceProvider.GetService<IIdentitySeedPolicy>() is not null)
        {
            return Task.CompletedTask;
        }

        throw new InvalidOperationException(
            $"{nameof(IIdentitySeedPolicy)} is not registered. Identity has no built-in seed shape: " +
            "the composition root must register one, and which one is which edition. Add " +
            "SaasIdentitySeedPolicy (roles Admin/Basic, root tenant grants the root permission set) " +
            "or PrivateIdentitySeedPolicy (roles Owner/User, never the root permission set) with " +
            "builder.Services.AddScoped<IIdentitySeedPolicy, <policy>>().");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
