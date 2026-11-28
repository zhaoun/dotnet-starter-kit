using FSH.Framework.Eventing.Abstractions;
using FSH.Modules.Files.Contracts.v1.DTOs;

namespace FSH.Modules.Files.Contracts.Events;

/// <summary>
/// Raised when a FileAsset's current object moves to a new storage key — its visibility changed, a
/// legacy key was moved under the <c>public/</c> root, or the current revision switched to another
/// immutable object. Consumers that persisted a URL for the old current object (a product image, a
/// user's avatar) must rewrite that URL: <see cref="RewriteUrl"/> does the rewrite and keeps whatever
/// base the URL was built with.
/// <para>
/// The old object may remain as historical content when a revision references it. The Files cleanup
/// handler deletes it only after no asset snapshot or revision references the key, so a current-key
/// switch never implicitly removes history.
/// </para>
/// </summary>
public sealed record FileStorageKeyChangedIntegrationEvent(
    Guid Id,
    DateTime OccurredOnUtc,
    string? TenantId,
    string CorrelationId,
    string Source,
    Guid FileAssetId,
    string OwnerType,
    Guid? OwnerId,
    string OldStorageKey,
    string NewStorageKey,
    Visibility Visibility,
    string? NewPublicUrl = null) : IIntegrationEvent
{
    /// <summary>
    /// The URL a consumer should store in place of <paramref name="currentUrl"/>, or <c>null</c> when
    /// <paramref name="currentUrl"/> is not a URL for <see cref="OldStorageKey"/> (the consumer has since
    /// moved on to another file, or never pointed at this one) and must be left alone. For a public file
    /// this is <see cref="NewPublicUrl"/> — the API's current public URL, which also repairs URLs stored
    /// with an outdated base — and otherwise the old URL re-pointed at <see cref="NewStorageKey"/>.
    /// </summary>
#pragma warning disable CA1055 // persisted URLs are strings (local storage produces server-relative paths)
    public string? ResolveUrl(string? currentUrl)
#pragma warning restore CA1055
    {
        var rewritten = RewriteUrl(currentUrl);
        return rewritten is null ? null : NewPublicUrl ?? rewritten;
    }

    /// <summary>
    /// Returns <paramref name="url"/> pointed at <see cref="NewStorageKey"/> when it addresses
    /// <see cref="OldStorageKey"/> (public URLs end with the key, whatever the base URL or bucket
    /// prefix), or <c>null</c> when the URL is for some other object and should be left alone.
    /// </summary>
#pragma warning disable CA1055 // persisted URLs are strings (local storage produces server-relative paths)
    public string? RewriteUrl(string? url)
#pragma warning restore CA1055
    {
        if (string.IsNullOrWhiteSpace(url) || !url.EndsWith(OldStorageKey, StringComparison.Ordinal))
        {
            return null;
        }

        // Guard against a key that merely shares a suffix with another path segment.
        var prefixLength = url.Length - OldStorageKey.Length;
        if (prefixLength > 0 && url[prefixLength - 1] != '/')
        {
            return null;
        }

        return string.Concat(url.AsSpan(0, prefixLength), NewStorageKey);
    }
}
