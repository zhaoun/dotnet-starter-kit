using FSH.Modules.Ai.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSH.Modules.Ai.Data.Configurations;

public sealed class AiExtensionStateConfiguration : IEntityTypeConfiguration<AiExtensionState>
{
    public void Configure(EntityTypeBuilder<AiExtensionState> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("AiExtensionStates");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ExtensionId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Enabled).IsRequired();
        builder.Property(x => x.UpdatedAtUtc).IsRequired().IsConcurrencyToken();
        builder.HasIndex(x => x.ExtensionId).IsUnique();
        builder.Ignore(x => x.DomainEvents);
    }
}
