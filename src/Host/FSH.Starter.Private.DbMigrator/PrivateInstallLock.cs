using FSH.Modules.Multitenancy.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Data.Common;

namespace FSH.Starter.Private.DbMigrator;

/// <summary>
/// Waits for PostgreSQL and serialises installers with a session-level advisory lock — the same two
/// protections the SaaS migrator has, reimplemented here rather than referenced.
///
/// The SaaS <c>FSH.Starter.DbMigrator</c> assembly is deliberately NOT referenced: it drags
/// <c>Modules.Billing</c> and the platform halves in through its project references, and a private
/// artifact containing the vendor control plane is exactly what this split exists to prevent. Everything
/// here goes through <see cref="TenantDbContext"/>, so the installer needs no provider package of its own.
/// </summary>
internal static class PrivateInstallLock
{
    /// <summary>
    /// Literal, not a computed expression, and it stays that way: <c>S2077</c> is right that any
    /// concatenation into raw SQL deserves suspicion, and an application lock key has no reason to be
    /// anything but a constant. Distinct from the SaaS key so two installs against one server do not
    /// queue behind each other.
    /// </summary>
    private const string AdvisoryLockSql = "SELECT pg_advisory_lock(1180205776)";

    public static async Task WaitForDatabaseAsync(
        IServiceScopeFactory scopeFactory,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(logger);

        var deadline = DateTime.UtcNow.AddMinutes(2);
        var delay = TimeSpan.FromMilliseconds(500);

        while (true)
        {
            var ready = false;
            using (var scope = scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();
                try
                {
                    ready = await db.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DbException ex)
                {
                    logger.LogWarning(ex, "Postgres not reachable yet; retrying.");
                }
            }

            if (ready)
            {
                return;
            }

            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("PostgreSQL did not become reachable within 2 minutes.");
            }

            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, TimeSpan.FromSeconds(10).Ticks));
        }
    }

    /// <summary>
    /// Holds a scope whose connection stays open for the returned object's lifetime: an advisory lock
    /// taken on a session EF closes between statements would be released immediately and silently.
    /// </summary>
    public static async Task<IInstallLock> AcquireAsync(
        IServiceScopeFactory scopeFactory,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(logger);

        var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TenantDbContext>();

        await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await db.Database.ExecuteSqlRawAsync(AdvisoryLockSql, cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Install advisory lock held.");
        return new InstallLock(scope, db);
    }

    internal interface IInstallLock : IAsyncDisposable
    {
    }

    private sealed class InstallLock(IServiceScope scope, TenantDbContext db) : IInstallLock
    {
        public async ValueTask DisposeAsync()
        {
            // Closing the connection releases a session-level advisory lock: no explicit unlock, and a
            // crash cannot leave the lock behind.
            await db.Database.CloseConnectionAsync().ConfigureAwait(false);
            await db.DisposeAsync().ConfigureAwait(false);
            scope.Dispose();
        }
    }
}
