using FSH.Modules.Files.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace FSH.Modules.Files.Data.Configurations;

public sealed class FileRevisionConfiguration : IEntityTypeConfiguration<FileRevision>
{
    public void Configure(EntityTypeBuilder<FileRevision> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("FileRevisions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property<string>("TenantId").IsRequired();
        builder.Property(x => x.FileAssetId).IsRequired();
        builder.Property(x => x.VersionNumber);
        builder.Property(x => x.OriginalFileName).IsRequired().HasMaxLength(260);
        builder.Property(x => x.ContentType).IsRequired().HasMaxLength(128);
        builder.Property(x => x.SizeBytes).IsRequired();
        builder.Property(x => x.StorageKey).HasMaxLength(512);
        builder.Property(x => x.StagingStorageKey).HasMaxLength(512);
        builder.Property(x => x.Status).HasConversion<int>().IsRequired();
        builder.Property(x => x.ScanStatus).HasConversion<int>().IsRequired();
        builder.Property(x => x.Source).HasConversion<int>().IsRequired();
        builder.Property(x => x.RestoredFromRevisionId);
        builder.Property(x => x.Note).HasMaxLength(500);
        builder.Property(x => x.CreatedByUserId).IsRequired().HasMaxLength(64);
        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UploadDeadline);
        builder.Property(x => x.ReservedBytes).IsRequired();

        builder.HasOne<FileRevision>()
            .WithMany()
            .HasForeignKey(x => x.RestoredFromRevisionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => new { x.FileAssetId, x.VersionNumber })
            .IsUnique()
            .HasFilter("\"VersionNumber\" IS NOT NULL")
            .HasDatabaseName("UX_FileRevision_AssetVersion");
        builder.HasIndex(x => new { x.FileAssetId, x.CreatedAtUtc })
            .IsDescending(false, true)
            .HasDatabaseName("IX_FileRevision_AssetHistory");
        // TenantId is the shadow property added by the default-on tenant isolation convention.
        // Neither index is unique: restores intentionally share immutable objects.
        builder.HasIndex("TenantId", nameof(FileRevision.StorageKey))
            .HasDatabaseName("IX_FileRevision_TenantStorageKey");
        builder.HasIndex("TenantId", nameof(FileRevision.StagingStorageKey))
            .HasDatabaseName("IX_FileRevision_TenantStagingKey");

        builder.ToTable("FileRevisions", t =>
        {
            t.HasCheckConstraint("CK_FileRevision_VersionNumber", "\"VersionNumber\" IS NULL OR \"VersionNumber\" > 0");
            t.HasCheckConstraint("CK_FileRevision_SizeBytes", "\"SizeBytes\" > 0");
            t.HasCheckConstraint("CK_FileRevision_ReservedBytes", "\"ReservedBytes\" >= 0");
        });

        builder.Ignore(x => x.DomainEvents);
    }
}
