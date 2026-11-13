using FSH.Modules.Ai.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSH.Modules.Ai.Data.Configurations;

public sealed class AiTokenUsageConfiguration : IEntityTypeConfiguration<AiTokenUsage>
{
    public void Configure(EntityTypeBuilder<AiTokenUsage> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("AiTokenUsages");
        builder.HasKey(x => x.Id);

        // Id is app-assigned (Guid.CreateVersion7) by AiTokenUsage.Record.
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Model).IsRequired().HasMaxLength(128);

        // Both composite indexes lead with the equality column and trail with the range column, which
        // is what the usage window query filters on.
        builder.HasIndex(x => new { x.UserId, x.OccurredAtUtc });
        builder.HasIndex(x => new { x.Model, x.OccurredAtUtc });
        builder.HasIndex(x => x.ConversationId);

        builder.Ignore(x => x.DomainEvents);
    }
}
