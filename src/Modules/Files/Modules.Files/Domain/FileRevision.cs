using FSH.Framework.Core.Domain;
using FSH.Modules.Auditing.Contracts;
using FSH.Modules.Files.Contracts.v1.DTOs;

namespace FSH.Modules.Files.Domain;

/// <summary>
/// One immutable content revision of a <see cref="FileAsset"/>. Pending revisions reserve upload
/// quota and point only at a staging object; published revisions point at immutable final content.
/// </summary>
public sealed class FileRevision : BaseEntity<Guid>, IAuditExempt
{
    public Guid FileAssetId { get; private set; }
    public int? VersionNumber { get; private set; }
    public string OriginalFileName { get; private set; } = default!;
    public string ContentType { get; private set; } = default!;
    public long SizeBytes { get; private set; }
    public string? StorageKey { get; private set; }
    public string? StagingStorageKey { get; private set; }
    public FileRevisionStatus Status { get; private set; }
    public ScanStatus ScanStatus { get; private set; }
    public FileRevisionSource Source { get; private set; }
    public Guid? RestoredFromRevisionId { get; private set; }
    public string? Note { get; private set; }
    public string CreatedByUserId { get; private set; } = default!;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTimeOffset? UploadDeadline { get; private set; }
    public long ReservedBytes { get; private set; }

    private FileRevision() { }

    public static FileRevision CreatePending(
        Guid id,
        Guid fileAssetId,
        string originalFileName,
        string contentType,
        long declaredSizeBytes,
        string? stagingStorageKey,
        FileRevisionSource source,
        string createdByUserId,
        DateTimeOffset uploadDeadline,
        long reservedBytes,
        string? note = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(contentType);
        ArgumentException.ThrowIfNullOrWhiteSpace(createdByUserId);
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Revision id must be supplied.", nameof(id));
        }
        if (fileAssetId == Guid.Empty)
        {
            throw new ArgumentException("File asset id must be supplied.", nameof(fileAssetId));
        }
        if (declaredSizeBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(declaredSizeBytes), "Declared size must be positive.");
        }
        if (reservedBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(reservedBytes), "Reserved bytes cannot be negative.");
        }
        if (source is not (FileRevisionSource.InitialUpload or FileRevisionSource.Replacement))
        {
            throw new ArgumentOutOfRangeException(nameof(source), source, "A pending upload must be initial or replacement content.");
        }

        return new FileRevision
        {
            Id = id,
            FileAssetId = fileAssetId,
            OriginalFileName = originalFileName,
            ContentType = contentType,
            SizeBytes = declaredSizeBytes,
            StagingStorageKey = stagingStorageKey,
            Status = FileRevisionStatus.PendingUpload,
            ScanStatus = ScanStatus.NotScanned,
            Source = source,
            Note = NormalizeNote(note),
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = DateTime.UtcNow,
            UploadDeadline = uploadDeadline,
            ReservedBytes = reservedBytes,
        };
    }

    public static FileRevision CreateRestored(
        Guid id,
        FileRevision source,
        int versionNumber,
        string createdByUserId,
        string? note = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(createdByUserId);
        if (id == Guid.Empty)
        {
            throw new ArgumentException("Revision id must be supplied.", nameof(id));
        }
        if (versionNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(versionNumber), "Version number must be positive.");
        }
        if (source.Status is not (FileRevisionStatus.Available or FileRevisionStatus.Quarantined))
        {
            throw new InvalidOperationException("Only published revisions can be restored.");
        }
        if (string.IsNullOrWhiteSpace(source.StorageKey))
        {
            throw new InvalidOperationException("A published revision must have a storage key.");
        }

        return new FileRevision
        {
            Id = id,
            FileAssetId = source.FileAssetId,
            VersionNumber = versionNumber,
            OriginalFileName = source.OriginalFileName,
            ContentType = source.ContentType,
            SizeBytes = source.SizeBytes,
            // Restore reuses the immutable source object; it does not copy bytes or reserve quota.
            StorageKey = source.StorageKey,
            Status = source.Status,
            ScanStatus = source.ScanStatus,
            Source = FileRevisionSource.Restore,
            RestoredFromRevisionId = source.Id,
            Note = NormalizeNote(note),
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = DateTime.UtcNow,
        };
    }

    /// <summary>
    /// Publishes pending content after its final object has been copied. Content metadata becomes
    /// immutable at this point; only visibility relocation and staging cleanup may still change it.
    /// </summary>
    public void Publish(int versionNumber, string storageKey, long actualSizeBytes, ScanStatus scanStatus)
    {
        if (Status != FileRevisionStatus.PendingUpload)
        {
            throw new InvalidOperationException($"Cannot publish a revision in status {Status}.");
        }
        if (versionNumber <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(versionNumber), "Version number must be positive.");
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(storageKey);
        if (actualSizeBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actualSizeBytes), "Actual size must be positive.");
        }

        VersionNumber = versionNumber;
        StorageKey = storageKey;
        SizeBytes = actualSizeBytes;
        ScanStatus = scanStatus;
        Status = scanStatus == ScanStatus.Infected ? FileRevisionStatus.Quarantined : FileRevisionStatus.Available;
        UploadDeadline = null;
        // The caller reconciles the reservation to the actual staging size before publishing.
        ReservedBytes = 0;
    }

    public void Fail()
    {
        if (Status != FileRevisionStatus.PendingUpload)
        {
            throw new InvalidOperationException($"Cannot fail a revision in status {Status}.");
        }

        Status = FileRevisionStatus.Failed;
        UploadDeadline = null;
    }

    /// <summary>Reconciles a pending quota reservation to the bytes actually present in staging.</summary>
    public void ReconcileReservation(long actualStagingBytes)
    {
        if (Status is not (FileRevisionStatus.PendingUpload or FileRevisionStatus.Failed))
        {
            throw new InvalidOperationException($"Cannot reconcile a reservation in status {Status}.");
        }
        if (actualStagingBytes < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(actualStagingBytes), "Staging size cannot be negative.");
        }

        ReservedBytes = actualStagingBytes;
    }

    public void RelocateStorage(string newStorageKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(newStorageKey);
        if (Status is not (FileRevisionStatus.Available or FileRevisionStatus.Quarantined))
        {
            throw new InvalidOperationException($"Cannot relocate a revision in status {Status}.");
        }
        if (string.Equals(StorageKey, newStorageKey, StringComparison.Ordinal))
        {
            return;
        }

        StorageKey = newStorageKey;
    }

    public void ClearStagingStorageKey()
    {
        if (Status is not (FileRevisionStatus.Available or FileRevisionStatus.Quarantined))
        {
            throw new InvalidOperationException($"Cannot clear staging cleanup state in status {Status}.");
        }

        StagingStorageKey = null;
    }

    private static string? NormalizeNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return null;
        }
        if (note.Length > 500)
        {
            throw new ArgumentOutOfRangeException(nameof(note), "Note cannot exceed 500 characters.");
        }

        return note.Trim();
    }
}
