using BadWolfTeamCity.Kit.Abstractions;

namespace BadWolfTeamCity.KitBuilder.TestPlugin;

/// <summary>Test-only provider for verifying the public plugin boundary; never builds a real kit.</summary>
public sealed class FixtureBuilder : IKitBuilder, IKitPublisher
{
    public Task<KitBuildResult?> BuildAsync(KitBuildContext context, IProgress<string> progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(context.Release.Configuration);
        return Task.FromResult<KitBuildResult?>(new KitBuildResult(@"C:\test\kit.zip")
        {
            Publication = new KitPublicationInfo("fixture", "1.2.3.5")
        });
    }

    public Task<KitPublishResult?> PublishAsync(KitPublishContext context,
        IProgress<string> progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(context.Publication?.Version ?? "");
        return Task.FromResult<KitPublishResult?>(new KitPublishResult(@"C:\test\published"));
    }
}
