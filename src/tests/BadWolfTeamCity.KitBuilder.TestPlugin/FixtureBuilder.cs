using BadWolfTeamCity.Kit.Abstractions;

namespace BadWolfTeamCity.KitBuilder.TestPlugin;

/// <summary>Test-only provider for verifying the public plugin boundary; never builds a real kit.</summary>
public sealed class FixtureBuilder : IKitBuilder
{
    public Task<KitBuildResult?> BuildAsync(KitBuildContext context, IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(context.Release.Configuration);
        return Task.FromResult<KitBuildResult?>(new KitBuildResult(@"C:\test\kit.zip"));
    }
}
