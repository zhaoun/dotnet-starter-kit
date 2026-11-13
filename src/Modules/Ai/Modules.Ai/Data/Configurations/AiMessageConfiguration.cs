using FSH.Modules.Ai.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSH.Modules.Ai.Data.Configurations;

public sealed class AiMessageConfiguration : IEntityTypeConfiguration<AiMessage>
{
    public void Configure(EntityTypeBuilder<AiMessage> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("AiMessages");
        builder.HasKey(x => x.Id);

        // Id is app-assigned (Guid.CreateVersion7) and messages attach only via the AiConversation
        // aggregate's nav collection. Without ValueGeneratedNever, EF tracks the populated Guid as
        // Modified → UPDATE-0-rows.
        builder.Property(x => x.Id).ValueGeneratedNever();

        builder.Property(x => x.Role).HasConversion<string>().HasMaxLength(32);
        builder.Property(x => x.Content).IsRequired().HasMaxLength(32768);

        // Tool and approval rows. Payload is the authoritative JSON and stays unbounded — capping it
        // would silently truncate a resume. Content remains the readable projection.
        builder.Property(x => x.ToolName).HasMaxLength(128);
        builder.Property(x => x.ToolCallId).HasMaxLength(128);

        builder.HasIndex(x => x.ConversationId);
        builder.HasIndex(x => new { x.ConversationId, x.ToolCallId });
        builder.Ignore(x => x.DomainEvents);
    }
}
