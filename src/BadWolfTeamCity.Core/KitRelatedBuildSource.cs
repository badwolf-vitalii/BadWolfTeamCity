using BadWolfTeamCity.Kit.Abstractions;

namespace BadWolfTeamCity.Core;

/// <summary>Related build metadata and independently scoped artifact services; no credentials exposed.</summary>
public sealed class KitRelatedBuildSource(TeamCityClient client, CancellationToken operationToken) : IKitRelatedBuildSource
{
    public async Task<IReadOnlyList<KitRelatedBuild>> ListFinishedAsync(string configurationId, int start, int count,
        CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(operationToken, cancellationToken);
        var token = linked.Token;
        token.ThrowIfCancellationRequested();
        var rows = await client.GetFinishedBuildPageAsync(configurationId, start, count, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return rows.Where(b => b.ConfigurationId == configurationId && b.State == "finished" && b.Id > 0)
            .Select(b => new KitRelatedBuild(
                new KitBuildInfo(client.Server.AbsoluteUri, b.Id, b.ConfigurationId, b.Configuration,
                    b.Version, b.Number, b.Branch, b.Revision, b.Status, b.State),
                new KitArtifactSource(client, b.Id, operationToken))).ToArray();
    }
}
