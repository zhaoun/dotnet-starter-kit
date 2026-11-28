using FSH.Modules.Files.Contracts.v1.DTOs;
using Mediator;

namespace FSH.Modules.Files.Contracts.v1.Commands;

public sealed record RestoreFileRevisionCommand(
    Guid FileAssetId,
    Guid RevisionId,
    string? Note = null) : ICommand<FileAssetDto>;
