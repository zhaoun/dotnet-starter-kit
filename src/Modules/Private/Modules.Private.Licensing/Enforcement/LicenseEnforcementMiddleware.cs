using FSH.Framework.Core.Exceptions;
using FSH.Modules.Private.Licensing.Localization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using System.Net;

namespace FSH.Modules.Private.Licensing;

/// <summary>
/// Marks an endpoint whose response is an <em>export</em> of the customer's own data, and which must
/// therefore keep working while a hard-expired license has the product in read-only mode.
///
/// <para>
/// Metadata rather than a path allowlist: a locked deployment is exactly the moment an operator is
/// editing infrastructure, and a list of URL strings would silently rot as routes are renamed. An
/// attribute travels with the endpoint it describes.
/// </para>
/// <para>
/// In this edition the two obvious export paths — <c>GET /files/{id}/url</c> (presigned download) and
/// the <c>/audits</c> reads — are safe-method GETs already, so they need no marker and the read-only
/// rule alone keeps exports working. This attribute exists for the non-GET export shape (a
/// <c>POST /reports/export</c> that renders a document and returns it): add
/// <see cref="LicenseEndpointExtensions.WithLicenseExport{TBuilder}"/> to it. The modules that ship
/// today are not decorated from here because editing their assemblies is out of this module's boundary.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class LicenseExportAllowedAttribute : Attribute;

/// <summary>
/// Marks the licensing endpoints themselves as always reachable. Without this, a deployment holding a bad
/// license could not import a good one — the gate would lock the door it is standing in front of.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class LicenseBootstrapAllowedAttribute : Attribute;

/// <summary>Endpoint-convention helpers for the two markers above.</summary>
public static class LicenseEndpointExtensions
{
    /// <summary>Keep this endpoint reachable while the license is hard-expired (read-only) — for exports.</summary>
    public static TBuilder WithLicenseExport<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithMetadata(new LicenseExportAllowedAttribute());
    }

    /// <summary>Keep this endpoint reachable whatever the license says — for the licensing surface itself.</summary>
    public static TBuilder WithLicenseBootstrap<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.WithMetadata(new LicenseBootstrapAllowedAttribute());
    }
}

/// <summary>
/// The license gate. Registered from <c>LicensingModule.ConfigureMiddleware</c>, which the framework
/// calls from <c>UseHeroCore</c> after <c>UseAuthentication</c> and before <c>UseAuthorization</c>:
/// the caller's identity is already known, and nothing has written a response yet.
///
/// <para>Decision table — state × HTTP method → outcome (bypass paths excluded, see below):</para>
/// <list type="table">
///   <listheader><term>state</term><description>outcome</description></listheader>
///   <item><term>Valid</term><description>everything passes</description></item>
///   <item><term>HardExpired</term><description>GET/HEAD/OPTIONS and endpoints marked
///     <see cref="LicenseExportAllowedAttribute"/> pass; every other method → 423 Locked</description></item>
///   <item><term>Missing</term><description>403 for any method</description></item>
///   <item><term>Malformed / UnknownKey / InvalidSignature / WrongDeployment</term><description>403 for any method</description></item>
///   <item><term>NotYetValid</term><description>403 for any method — the document is genuine but the vendor
///     has not released it, so treating it as licensed would be a lie</description></item>
///   <item><term>supportEndsUtc / updatesEndsUtc lapsed</term><description>nothing is blocked; both appear in
///     the status payload only</description></item>
/// </list>
/// <para>
/// Always allowed, in every state including the 403 ones: health probes, the licensing endpoints
/// themselves, token issue/refresh, forgot/reset password, and the OpenAPI/scalar documents. Static files
/// never reach this middleware (<c>UseStaticFiles</c> short-circuits earlier in the pipeline).
/// </para>
/// <para>
/// <strong>Why 423 and not 403 or 424.</strong> 403 is kept for "this deployment is not licensed", which
/// is a different conversation from "your license ran out" — the client can branch on the code instead of
/// parsing prose. 423 Locked says exactly what is true: the resource exists and is known, but writes are
/// locked by policy. 424 Failed Dependency would claim a downstream dependency failed, and none did.
/// </para>
/// </summary>
public sealed class LicenseEnforcementMiddleware
{
    /// <summary>
    /// Authentication-recovery paths that must work with no license at all. Matched on the request path
    /// (suffix) rather than by metadata, because these are other modules' endpoints and this module cannot
    /// attach metadata to another assembly's routes.
    /// </summary>
    private static readonly string[] BootstrapPathSuffixes =
    [
        "/token/issue",
        "/token/refresh",
        "/forgot-password",
        "/reset-password"
    ];

    /// <summary>
    /// Framework-owned paths that are never license-gated: health probes (mapped after this middleware, so
    /// they must be allowed explicitly) and OpenAPI/scalar, which normally short-circuit earlier in the
    /// pipeline and are listed only as a belt-and-braces.
    /// </summary>
    private static readonly string[] BootstrapPathPrefixes =
    [
        "/health",
        "/scalar",
        "/openapi"
    ];

    private readonly RequestDelegate _next;
    private readonly ILicenseStateService _stateService;

    public LicenseEnforcementMiddleware(RequestDelegate next, ILicenseStateService stateService)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(stateService);
        _next = next;
        _stateService = stateService;
    }

    /// <summary>Runs the gate for one request.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (IsBootstrap(context))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        var state = await _stateService.GetAsync(context.RequestAborted).ConfigureAwait(false);

        if (state.IsBlocked)
        {
            throw new ForbiddenException(
                $"This deployment is not licensed ({state.Reason}). Import a valid license document.")
                .Localized<LicensingResources>("Licensing.Rejected", state.Reason);
        }

        if (state.IsReadOnly
            && !state.MethodAllowedWhileReadOnly(context.Request.Method)
            && !IsExportEndpoint(context))
        {
            throw new CustomException(
                "The license has expired, so the product is read-only. Reads and exports still work.",
                [state.Reason],
                HttpStatusCode.Locked)
                .Localized<LicensingResources>("Licensing.ReadOnly");
        }

        await _next(context).ConfigureAwait(false);
    }

    private static bool IsBootstrap(HttpContext context)
    {
        var endpoint = context.GetEndpoint();

        // Our own surface opts in by metadata, so it never depends on a string staying accurate.
        if (endpoint?.Metadata.GetMetadata<LicenseBootstrapAllowedAttribute>() is not null)
        {
            return true;
        }

        // An unmatched request (no endpoint) is already a 404 downstream; inventing a 403 for it would
        // hide the real cause from the operator, so it is left alone.
        if (endpoint is null)
        {
            return true;
        }

        var path = context.Request.Path.Value ?? string.Empty;

        return BootstrapPathPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            || BootstrapPathSuffixes.Any(suffix => path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsExportEndpoint(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<LicenseExportAllowedAttribute>() is not null;
}
