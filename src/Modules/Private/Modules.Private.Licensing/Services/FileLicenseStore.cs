using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FSH.Modules.Private.Licensing;

/// <summary>
/// File-backed license storage for a private installation.
///
/// <para>
/// <strong>Why files and not a table.</strong> The private edition's schema is deliberately the core
/// schema and nothing else: no license table, no EF context, no migration. The license is deployment
/// infrastructure (like a config file or a TLS key), it must survive a database restore, and it must be
/// readable by the DbMigrator before any schema exists. Two files under <c>PrivateOptions:DataDirectory</c>:
/// <c>deployment-id.txt</c> and <c>license.json</c>.
/// </para>
///
/// <para>
/// <strong>Concurrency.</strong> Singleton. The hot path (every HTTP request) reads an immutable
/// <see cref="LicenseSnapshot"/> with a volatile field read and only re-verifies when the license file's
/// last-write stamp changed, so requests never queue behind a lock — the same "hold an immutable
/// snapshot, swap it atomically" shape <c>ModuleLoader</c> and the Auditing enricher array use. Writers
/// (import, first-run id creation, a detected file change) serialize on <see cref="_gate"/>. An
/// out-of-process file replacement is picked up on the next read.
/// </para>
///
/// <para>
/// <strong>Trust.</strong> The file's location grants nothing; only the signature does (see
/// <c>LicensingModule</c> remarks). A hand-edited <c>license.json</c> simply stops verifying.
/// </para>
/// </summary>
public sealed class FileLicenseStore : ILicenseStore, IDisposable
{
    /// <summary>Name of the file holding this installation's deployment id.</summary>
    public const string DeploymentIdFileName = "deployment-id.txt";

    /// <summary>Name of the file holding the signed license document.</summary>
    public const string LicenseFileName = "license.json";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly PrivateOptions _options;
    private readonly LicenseVerifier _verifier;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<FileLicenseStore> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private LicenseSnapshot? _snapshot;
    private string? _deploymentId;

    public FileLicenseStore(
        IOptions<PrivateOptions> options,
        LicenseVerifier verifier,
        TimeProvider timeProvider,
        ILogger<FileLicenseStore> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(verifier);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);

        _options = options.Value;
        _verifier = verifier;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async ValueTask<string> GetDeploymentIdAsync(CancellationToken cancellationToken = default)
    {
        var cached = Volatile.Read(ref _deploymentId);
        if (cached is not null)
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await EnsureDeploymentIdCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<LicenseSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
    {
        var deploymentId = await GetDeploymentIdAsync(cancellationToken).ConfigureAwait(false);
        var cached = Volatile.Read(ref _snapshot);
        var stamp = ReadLicenseTimestampUtc();

        // Hot path: the file has not moved since we verified it, so the cached verdict still stands.
        if (cached is not null && cached.SourceTimestampUtc == stamp)
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Re-check under the gate: several requests can notice the same stamp change, only one of
            // them should pay for the re-read and the re-verification.
            var current = Volatile.Read(ref _snapshot);
            var currentStamp = ReadLicenseTimestampUtc();
            if (current is not null && current.SourceTimestampUtc == currentStamp)
            {
                return current;
            }

            return RefreshCore(deploymentId, currentStamp);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<LicenseImportOutcome> ImportAsync(string document, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(document);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var deploymentId = await EnsureDeploymentIdCoreAsync(cancellationToken).ConfigureAwait(false);
            var result = _verifier.Verify(document, deploymentId);

            if (result.IsUnusable)
            {
                // Refuse without touching what is already installed: a bad file must never be able to
                // lock a working deployment out of its own license.
                _logger.LogWarning(
                    "License import refused ({State}: {Reason}); the installed license is left in place.",
                    result.State, result.Reason);

                var still = Volatile.Read(ref _snapshot)
                    ?? RefreshCore(deploymentId, ReadLicenseTimestampUtc());

                return new LicenseImportOutcome(false, still, result.Reason);
            }

            var path = WriteLicenseAtomically(document);
            var stamp = SafeLastWriteUtc(path);

            var snapshot = new LicenseSnapshot(
                deploymentId, result, _timeProvider.GetUtcNow().UtcDateTime, document, stamp);

            Volatile.Write(ref _snapshot, snapshot);

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation(
                    "License {LicenseId} installed for deployment {DeploymentId} (state {State}, key {KeyId}).",
                    result.Payload?.LicenseId, deploymentId, result.State, result.KeyId);
            }

            return new LicenseImportOutcome(true, snapshot, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Reads or (once, ever) creates <c>deployment-id.txt</c>. Called only while <see cref="_gate"/> is
    /// held. The create path goes through a temp file + <see cref="File.Move(string, string, bool)"/>
    /// with overwrite disabled, so two hosts booting against one shared directory cannot both mint an id:
    /// the loser sees the winner's file and adopts it.
    /// </summary>
    private async ValueTask<string> EnsureDeploymentIdCoreAsync(CancellationToken cancellationToken)
    {
        var cached = Volatile.Read(ref _deploymentId);
        if (cached is not null)
        {
            return cached;
        }

        EnsureDirectory();
        var path = Path.Combine(_options.DataDirectory, DeploymentIdFileName);

        var onDisk = await TryReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        if (IsValidDeploymentId(onDisk))
        {
            var adopted = onDisk!.Trim();
            Volatile.Write(ref _deploymentId, adopted);
            return adopted;
        }

        if (onDisk is not null)
        {
            // A present-but-unusable id file. Never rewritten: the file is the customer's proof of which
            // id their license was bought for, so a corrupt value is reported, not silently replaced.
            _logger.LogError(
                "{Path} exists but does not hold a GUID; refusing to generate a new deployment id. Repair the file by hand.",
                path);
            throw new InvalidOperationException($"{DeploymentIdFileName} is present but corrupt; refusing to mint a new deployment id.");
        }

        var candidate = Guid.NewGuid().ToString("D");
        TryCreateExclusive(path, candidate);

        // Re-read whatever is now on disk, whether we or another process won the write.
        var final = await TryReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        if (!IsValidDeploymentId(final))
        {
            throw new InvalidOperationException($"Unable to establish a deployment id at {path}.");
        }

        var established = final!.Trim();
        Volatile.Write(ref _deploymentId, established);
        return established;
    }

    private LicenseSnapshot RefreshCore(string deploymentId, DateTime sourceStamp)
    {
        var path = Path.Combine(_options.DataDirectory, LicenseFileName);
        var text = File.Exists(path) ? TryReadAllText(path) : null;
        var result = _verifier.Verify(text, deploymentId);

        // No "license file missing" log here: this runs on the request path, and an unlicensed
        // installation would repeat the line on every call. GET /licensing reports the same fact on demand.
        var snapshot = new LicenseSnapshot(
            deploymentId, result, _timeProvider.GetUtcNow().UtcDateTime, text, sourceStamp);

        Volatile.Write(ref _snapshot, snapshot);
        return snapshot;
    }

    private string WriteLicenseAtomically(string document)
    {
        EnsureDirectory();
        var path = Path.Combine(_options.DataDirectory, LicenseFileName);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        File.WriteAllText(temp, document, Utf8NoBom);
        File.Move(temp, path, overwrite: true);

        if (File.Exists(temp))
        {
            File.Delete(temp);
        }

        return path;
    }

    private void EnsureDirectory() => Directory.CreateDirectory(_options.DataDirectory);

    private DateTime ReadLicenseTimestampUtc()
    {
        try
        {
            var path = Path.Combine(_options.DataDirectory, LicenseFileName);
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        }
        catch (IOException ex)
        {
            // An unreadable directory means "unknown", which forces a refresh (and fail-closed verdicts)
            // rather than trusting a stale stamp forever.
            _logger.LogWarning(ex, "Could not stat the license directory; forcing a re-read.");
            return DateTime.MinValue;
        }
    }

    private static DateTime SafeLastWriteUtc(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (IOException)
        {
            return DateTime.MinValue;
        }
    }

    private async ValueTask<string?> TryReadAllTextAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            return await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not read {Path} (locked or unreadable).", path);
            return null;
        }
    }

    private string? TryReadAllText(string path)
    {
        try
        {
            return File.ReadAllText(path, Encoding.UTF8);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not read {Path} (locked or unreadable).", path);
            return null;
        }
    }

    /// <summary>
    /// Creates the id file without overwriting. When another process won the race the move throws and the
    /// caller simply re-reads and adopts the winner's value.
    /// </summary>
    private static void TryCreateExclusive(string path, string contents)
    {
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, contents, Utf8NoBom);
            File.Move(temp, path, overwrite: false);
        }
        catch (IOException)
        {
            // Another instance got there first — nothing to do but let the caller read its value.
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static bool IsValidDeploymentId(string? value) =>
        value is not null && Guid.TryParse(value.Trim(), out _);

    /// <summary>Disposes the writer gate. The store lives for the process, so this only runs on shutdown.</summary>
    public void Dispose() => _gate.Dispose();
}
