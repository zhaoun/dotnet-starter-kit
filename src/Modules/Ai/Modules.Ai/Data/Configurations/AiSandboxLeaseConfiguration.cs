using FSH.Modules.Ai.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSH.Modules.Ai.Data.Configurations;

public sealed class AiSandboxLeaseConfiguration : IEntityTypeConfiguration<AiSandboxLease>
{
    public void Configure(EntityTypeBuilder<AiSandboxLease> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("AiSandboxLeases");
        builder.HasKey(x => x.Id);

        // App-assigned (Guid.CreateVersion7); letting EF generate would track a populated key as Modified.
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Backend).IsRequired().HasMaxLength(32);
        builder.Property(x => x.SandboxId).HasMaxLength(128);
        builder.Property(x => x.SandboxDomain).HasMaxLength(255);
        builder.Property(x => x.ProtectedEnvdToken).HasMaxLength(2048);
        builder.Property(x => x.EnvdVersion).HasMaxLength(32);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(32);

        // One lease row per conversation, ever. This is the guard against two callers racing to
        // acquire and leaking a sandbox each: the second insert loses.
        builder.HasIndex(x => x.ConversationId).IsUnique();

        // Renewals and releases can land together; the version makes the loser fail rather than
        // silently overwrite the winner's expiry.
        builder.Property(x => x.Version).IsConcurrencyToken();

        builder.HasIndex(x => new { x.Status, x.ExpiresAtUtc });
        builder.Ignore(x => x.DomainEvents);
    }
}

public sealed class AiSandboxInvocationConfiguration : IEntityTypeConfiguration<AiSandboxInvocation>
{
    public void Configure(EntityTypeBuilder<AiSandboxInvocation> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("AiSandboxInvocations");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.ToolName).IsRequired().HasMaxLength(64);
        builder.Property(x => x.Reason).IsRequired().HasMaxLength(512);

        builder.HasIndex(x => x.LeaseId);
        builder.HasIndex(x => x.ConversationId);
        builder.HasIndex(x => x.StartedAtUtc);
        builder.Ignore(x => x.DomainEvents);
    }
}