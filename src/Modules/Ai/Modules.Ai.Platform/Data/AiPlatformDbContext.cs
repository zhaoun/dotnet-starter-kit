using FSH.Modules.Ai.Platform.Domain;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Ai.Platform.Data;

public sealed class AiPlatformDbContext(DbContextOptions<AiPlatformDbContext> options) : DbContext(options)
{
    public const string Schema = "ai_platform";
    public const string MigrationsAssembly = "FSH.Platform.Migrations.PostgreSQL";

    public DbSet<AiPlatformSetting> Settings => Set<AiPlatformSetting>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AiPlatformDbContext).Assembly);
    }
}
