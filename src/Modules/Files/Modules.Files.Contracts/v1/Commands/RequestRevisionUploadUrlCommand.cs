using FSH.Modules.Files.Contracts.v1.DTOs;
using Mediator;

namespace FSH.Modules.Files.Contracts.v1.Commands;

public sealed record RequestRevisionUploadUrlCommand(
    Guid FileAssetId,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Category,
    string? Note = null) : ICommand<PresignedUploadResponse>;
