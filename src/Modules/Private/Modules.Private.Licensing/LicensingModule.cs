using Asp.Versioning;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Web.Modules;
using FSH.Modules.Private.Licensing.Contracts.Authorization;
using FSH.Modules.Private.Licensing.Features.v1.GetDeploymentId;
using FSH.Modules.Private.Licensing.Features.v1.GetLicenseStatus;
using FSH.Modules.Private.Licensing.Features.v1.ImportLicense;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace FSH.Modules.Private.Licensing;

/// <summary>
/// The private/on-prem <strong>offline license</strong> module: a signed JSON document bound to this
/// installation's deployment id, verified with public keys compiled into this assembly, stored as a file
/// next to that id, and enforced by one post-authentication middleware.
///
/// <para><strong>What "offline" means here, concretely.</strong> This module contains no
/// <c>HttpClient</c>, no <c>IHttpClientFactory</c>, no socket, no telemetry and no phone-home: there is
/// no code path that could reach the vendor, so an air-gapped installation behaves identically to a
/// connected one. Verification is local CPU work against the embedded key. Nothing is written to a
/// database — the private edition's schema stays the core schema (see <see cref="FileLicenseStore"/> for
/// why the license is files and not tables).</para>
///
/// <para><strong>Security model — what the check actually buys.</strong> Trust comes from the signature
/// under the compiled public <em>key</em>, not from where the file sits on disk: an attacker with write
/// access to the data directory gains nothing, because they cannot produce a payload that verifies
/// against a key they do not have the private half of. Conversely, this is an <em>entitlement</em>
/// mechanism, not anti-piracy: anyone who can modify the binary can also replace the embedded key or the
/// gate, and we do not claim otherwise. Tamper-resistance of the executable is explicitly out of scope —
/// the honest threat model is "the customer's own installation, licensed honestly, with no accidental
/// cross-deployment reuse and a clear audit trail", and the design is sized to exactly that.
/// The signing key and the vendor's signing tool live outside this repository; a fresh clone can verify
/// documents but can never mint one.</para>
///
/// <para><strong>Product rule this module encodes.</strong> Expiry never locks data away from its owner.
/// A hard-expired license puts the product in read-only mode (writes → 423, reads/exports keep working);
/// a missing or non-verifiable document is the only 403 case; and the two entitlement dates that matter
/// commercially — support end and update end — are <em>reported, never enforced</em>, because a lapsed
/// support term is a conversation, not an outage. See
/// <see cref="LicenseEnforcementMiddleware"/> for the full decision table.</para>
///
/// <para><strong>Wiring.</strong> Order 900 — higher than any existing module — so this gate is the last
/// middleware the framework registers and the last endpoint map runs. Loaded only by the private
/// composition root, and self-sufficient: it brings its own permission catalog (platform modules register
/// theirs by existing, so a private build that omits them simply never advertises those permissions),
/// its own options binding and a <see cref="TimeProvider"/> fallback.</para>
/// </summary>
public sealed class LicensingModule : IModule
{
    /// <summary>
    /// Registers the private edition's licensing surface: its permissions, its options section and the
    /// file-backed verification stack. Everything here is a singleton — the license is process-wide state
    /// read on every request, and the snapshot it publishes is immutable and swapped atomically.
    /// </summary>
    public void ConfigureServices(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // The private edition's catalog entry for Licensing.*. Platform modules register their own sets
        // the same way; whichever assemblies ship decide what can be granted.
        PermissionConstants.Register(LicensingPermissions.All);

        builder.Services.AddOptions<PrivateOptions>()
            .BindConfiguration(nameof(PrivateOptions))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // The framework registers TimeProvider.System with Persistence; this module must also work in a
        // host that is being assembled before that call, and TryAdd keeps whoever registered it in charge.
        builder.Services.TryAddSingleton(TimeProvider.System);

        builder.Services.AddSingleton<ILicenseSigningKeyProvider, CompiledLicenseSigningKeyProvider>();
        builder.Services.AddSingleton<LicenseVerifier>();
        builder.Services.AddSingleton<ILicenseStore, FileLicenseStore>();
        builder.Services.AddSingleton<ILicenseStateService, LicenseStateService>();
    }

    /// <summary>
    /// Installs the gate. The framework calls this from <c>UseHeroCore</c> at the point that is after
    /// <c>UseAuthentication</c> and before <c>UseAuthorization</c> (see
    /// <c>BuildingBlocks/Web/Extensions.cs</c>), which is exactly where a license decision belongs: the
    /// caller is known, permissions have not been evaluated yet, and no handler has run.
    /// </summary>
    public void ConfigureMiddleware(IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseMiddleware<LicenseEnforcementMiddleware>();
    }

    /// <summary>Maps <c>api/v{version:apiVersion}/licensing</c>.</summary>
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var versionSet = endpoints.NewApiVersionSet()
            .HasApiVersion(new ApiVersion(1))
            .ReportApiVersions()
            .Build();

        // RequireAuthorization on the group: reading or changing the license of a production installation
        // is an operator action, never an anonymous one. The bootstrap metadata below is what keeps these
        // routes reachable when the license itself is the thing being fixed.
        var group = endpoints.MapGroup("api/v{version:apiVersion}/licensing")
            .WithTags("Licensing")
            .WithApiVersionSet(versionSet)
            .RequireAuthorization()
            .WithLicenseBootstrap();

        GetLicenseStatusEndpoint.Map(group);
        GetDeploymentIdEndpoint.Map(group);
        UpsertLicenseEndpoint.Map(group);
    }
}
