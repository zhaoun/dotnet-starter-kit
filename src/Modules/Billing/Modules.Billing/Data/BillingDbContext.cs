using FSH.Modules.Billing.Domain;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Billing.Data;

/// <summary>
/// Billing data lives in the main application database rather than per-tenant databases because
/// invoices and subscriptions are an administrative concern that needs cross-tenant visibility.
/// Tenant ownership is represented as an explicit <c>TenantId</c> column and filtered in query
/// services.
/// </summary>
public sealed class BillingDbContext : DbContext
{
    public const string Schema = "billing";

    /// <summary>
    /// The assembly holding this context's EF Core migrations. Pinned (not read from
    /// DatabaseOptions.MigrationsAssembly) because Billing belongs to the SaaS-only delivery plane:
    /// the private/on-prem edition never registers this context, so its binaries must not carry
    /// these migrations.
    /// </summary>
    public const string MigrationsAssembly = "FSH.Platform.Migrations.PostgreSQL";

    public BillingDbContext(DbContextOptions<BillingDbContext> options) : base(options) { }

    public DbSet<BillingPlan> Plans => Set<BillingPlan>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLineItem> InvoiceLineItems => Set<InvoiceLineItem>();
    public DbSet<UsageSnapshot> UsageSnapshots => Set<UsageSnapshot>();
    public DbSet<Wallet> Wallets => Set<Wallet>();
    public DbSet<WalletTransaction> WalletTransactions => Set<WalletTransaction>();
    public DbSet<TopupRequest> TopupRequests => Set<TopupRequest>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(BillingDbContext).Assembly);
    }
}
