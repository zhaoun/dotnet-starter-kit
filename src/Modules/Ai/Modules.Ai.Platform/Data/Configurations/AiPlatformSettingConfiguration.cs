using FSH.Modules.Ai.Platform.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSH.Modules.Ai.Platform.Data.Configurations;

public sealed class AiPlatformSettingConfiguration : IEntityTypeConfiguration<AiPlatformSetting>
{
    public void Configure(EntityTypeBuilder<AiPlatformSetting> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("AiPlatformSettings");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Key).IsRequired().HasMaxLength(128);
        builder.HasIndex(x => x.Key).IsUnique();
        builder.Property(x => x.Value).IsRequired().HasMaxLength(2048);
        builder.Property(x => x.UpdatedAtUtc).IsRequired();
        builder.Property(x => x.Version).IsConcurrencyToken();
        builder.Ignore(x => x.DomainEvents);
    }
}
