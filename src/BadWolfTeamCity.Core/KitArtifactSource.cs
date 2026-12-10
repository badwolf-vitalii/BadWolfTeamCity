using System.Collections.Concurrent;
using BadWolfTeamCity.Kit.Abstractions;

namespace BadWolfTeamCity.Core;

/// <summary>Expose only enumerated artifacts of the selected build, without passing credentials.</summary>
public sealed class KitArtifactSource(TeamCityClient client, long buildId, CancellationToken operationToken)
    : IKitArtifactSource
{
    private readonly ConcurrentDictionary<string, TeamCityArtifact> _items = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<KitArtifact>> ListAsync(string? folderId = null,
        CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(operationToken, cancellationToken);
        var ct = linked.Token;
        ct.ThrowIfCancellationRequested();
        string? href = null;
        if (folderId is not null)
        {
            if (!_items.TryGetValue(folderId, out var folder) || !folder.CanBrowse)
                throw new ArgumentException("Select a folder returned by this artifact source.", nameof(folderId));
            href = folder.ChildrenHref;
        }

        var entries = await client.GetArtifactsAsync(buildId, href, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return entries.Select(item =>
        {
            var id = Guid.NewGuid().ToString("N");
            _items[id] = item;
            return new KitArtifact(id, item.Name, item.Size, item.CanDownload, item.CanBrowse);
        }).ToArray();
    }

    public async Task DownloadAsync(string artifactId, string destination,
        IProgress<KitDownloadProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(operationToken, cancellationToken);
        var ct = linked.Token;
        ct.ThrowIfCancellationRequested();
        if (!_items.TryGetValue(artifactId, out var artifact) || !artifact.CanDownload)
            throw new ArgumentException("Select a downloadable artifact returned by this source.", nameof(artifactId));
        await client.DownloadArtifactAsync(buildId, artifact, destination,
            progress is null ? null : new DownloadProgressAdapter(progress), ct).ConfigureAwait(false);
    }

    private sealed class DownloadProgressAdapter(IProgress<KitDownloadProgress> progress)
        : IProgress<ArtifactDownloadProgress>
    {
        public void Report(ArtifactDownloadProgress value) =>
            progress.Report(new KitDownloadProgress(value.BytesReceived, value.TotalBytes));
    }
}
