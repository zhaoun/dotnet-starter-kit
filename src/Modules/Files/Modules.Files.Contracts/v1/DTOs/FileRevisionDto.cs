namespace FSH.Modules.Files.Contracts.v1.DTOs;

public sealed record FileRevisionDto(
    Guid Id,
    Guid FileAssetId,
    int VersionNumber,
    string OriginalFileName,
    string ContentType,
    long SizeBytes,
    FileRevisionStatus Status,
    int ScanStatus,
    FileRevisionSource Source,
    Guid? RestoredFromRevisionId,
    string? Note,
    string CreatedByUserId,
    DateTime CreatedAtUtc,
    bool IsCurrent);
