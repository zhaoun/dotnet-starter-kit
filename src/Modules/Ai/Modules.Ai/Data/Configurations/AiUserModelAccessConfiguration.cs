using FSH.Modules.Ai.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSH.Modules.Ai.Data.Configurations;

public sealed class AiUserModelAccessConfiguration : IEntityTypeConfiguration<AiUserModelAccess>
{
    public void Configure(EntityTypeBuilder<AiUserModelAccess> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("AiUserModelAccess");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.AllowedModelsCsv).IsRequired().HasMaxLength(4096);

        // One row per user per tenant; Finbuckle's AdjustUniqueIndexes extends this to (UserId, TenantId).
        builder.HasIndex(x => x.UserId).IsUnique();

        builder.Ignore(x => x.DomainEvents);
    }
}