using FSH.Modules.Ai.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSH.Modules.Ai.Data.Configurations;

public sealed class AiConversationConfiguration : IEntityTypeConfiguration<AiConversation>
{
    public void Configure(EntityTypeBuilder<AiConversation> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("AiConversations");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Title).IsRequired().HasMaxLength(200);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
        builder.Property(x => x.ApprovalMode).HasConversion<string>().HasMaxLength(32);
        builder.Property(x => x.ModelId).HasMaxLength(128);

        // Session-resumption state. SessionState is a serialized agent session and stays unbounded on
        // purpose — capping it would silently truncate a resume. The others are fixed-width because
        // they are identifiers and hashes, not payloads.
        builder.Property(x => x.SessionContinuationId).HasMaxLength(256);
        builder.Property(x => x.SessionPartitionKey).HasMaxLength(512);
        builder.Property(x => x.AgentFingerprint).HasMaxLength(128);
        builder.Property(x => x.ProviderEndpointHash).HasMaxLength(64); // SHA-256 hex

        builder.HasIndex(x => x.CreatedByUserId);
        builder.HasIndex(x => x.Status);
        builder.HasIndex(x => x.IsDeleted);
        builder.Property(x => x.DeletedBy).HasMaxLength(64);

        builder.HasMany(x => x.Messages).WithOne()
            .HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);

        builder.Ignore(x => x.DomainEvents);
    }
}
