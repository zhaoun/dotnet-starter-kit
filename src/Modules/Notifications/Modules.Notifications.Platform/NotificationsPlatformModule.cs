using FSH.Framework.Eventing;
using FSH.Framework.Web.Modules;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;

namespace FSH.Modules.Notifications.Platform;

/// <summary>
/// Notifications Platform module: the SaaS-only billing / tenant-lifecycle email plumbing that was
/// previously part of core Notifications. It lives in its own assembly so a Core-only (private) host
/// can omit it entirely and ship zero billing code. It carries no endpoints and registers no
/// permissions — the permission catalog and inbox belong to core Notifications (order 750). Order 751
/// keeps its integration-event handlers registered immediately after the core module.
/// </summary>
public sealed class NotificationsPlatformModule : IModule
{
    public void ConfigureServices(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // Subscribe to cross-module billing/tenant-lifecycle integration events handled by this assembly.
        builder.Services.AddIntegrationEventHandlers(typeof(NotificationsPlatformModule).Assembly);
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        // No endpoints — this module is a pure integration-event consumer.
    }
}
