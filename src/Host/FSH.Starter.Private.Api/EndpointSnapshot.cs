using FSH.Framework.Shared.Identity.Authorization;
using Microsoft.AspNetCore.Routing;
using System.Reflection;

namespace FSH.Starter.Private.Api;

/// <summary>
/// Enumerates the composed endpoint list without starting the pipeline. Used only by
/// <c>--dump-endpoints</c>: its output is what the release manifest records and what a reviewer diffs
/// against the expected private surface. Keeping it in the host — rather than in a test that would have
/// to re-host the same composition — means the list it prints is the list the product actually serves.
/// </summary>
internal static class EndpointSnapshot
{
    internal static int Write(WebApplication app, Assembly[] moduleAssemblies)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(moduleAssemblies);

        var dataSource = app.Services.GetRequiredService<EndpointDataSource>();

        var routes = dataSource.Endpoints
            .OfType<RouteEndpoint>()
            .Select(endpoint => new
            {
                Methods = string.Join(",", endpoint.Metadata
                    .GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? (IEnumerable<string>)[]),
                Route = endpoint.RoutePattern.RawText ?? string.Empty,
                Permissions = string.Join(",", endpoint.Metadata
                    .GetMetadata<IRequiredPermissionMetadata>()?.RequiredPermissions ?? []),
            })
            .OrderBy(r => r.Route, StringComparer.Ordinal)
            .ToList();

        Console.WriteLine("MODULES " + string.Join(",", moduleAssemblies.Select(a => a.GetName().Name).Order(StringComparer.Ordinal)));
        foreach (var route in routes)
        {
            Console.WriteLine($"ENDPOINT {route.Methods} {route.Route} [{route.Permissions}]");
        }

        Console.WriteLine($"TOTAL {routes.Count}");
        return 0;
    }
}
