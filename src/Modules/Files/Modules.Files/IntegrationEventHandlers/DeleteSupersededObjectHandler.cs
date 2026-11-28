using FSH.Framework.Eventing.Abstractions;
using FSH.Modules.Files.Contracts.Events;
using FSH.Modules.Files.Services;

namespace FSH.Modules.Files.IntegrationEventHandlers;

/// <summary>
/// The durable half of a storage move. <see cref="FileStorageRelocator"/> tries to delete the old object
/// right after committing the move, but that attempt can fail silently (the store swallows errors) or be
/// lost to a crash, and on a Public → Private flip the leftover would stay anonymously readable under
/// <c>public/</c>. This event also fires when the current revision switches to another immutable
/// object; in that case the old object may be legitimate history. The handler therefore asks the
/// relocator to delete only when neither a FileAsset snapshot nor any FileRevision references the key,
/// and throws while an unreferenced object is still present so the outbox retries with backoff.
/// </summary>
public sealed class DeleteSupersededObjectHandler(FileStorageRelocator relocator)
    : IIntegrationEventHandler<FileStorageKeyChangedIntegrationEvent>
{
    public Task HandleAsync(FileStorageKeyChangedIntegrationEvent @event, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(@event);
        return relocator.DeleteIfUnreferencedAsync(@event.FileAssetId, @event.OldStorageKey, ct);
    }
}
