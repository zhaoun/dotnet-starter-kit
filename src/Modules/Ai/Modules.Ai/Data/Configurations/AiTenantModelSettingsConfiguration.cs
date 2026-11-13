using FSH.Modules.Ai.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSH.Modules.Ai.Data.Configurations;

public sealed class AiTenantModelSettingsConfiguration : IEntityTypeConfiguration<AiTenantModelSettings>
{
    public void Configure(EntityTypeBuilder<AiTenantModelSettings> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("AiTenantModelSettings");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.AllowedModelsCsv).IsRequired().HasMaxLength(4096);
        builder.Property(x => x.DefaultModel).HasMaxLength(128);

        // One row per tenant. Declare the typed shadow property before indexing it — HasIndex alone
        // would create an untyped shadow and fail model build. Finbuckle's IsMultiTenant() reuses this
        // property, and AdjustUniqueIndexes skips indexes that already contain TenantId.
        builder.Property<string>("TenantId");
        builder.HasIndex("TenantId").IsUnique();

        builder.Ignore(x => x.DomainEvents);
    }
}