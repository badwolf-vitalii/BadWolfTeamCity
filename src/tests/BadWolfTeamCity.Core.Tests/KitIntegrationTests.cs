using System.Net;
using System.Text;
using BadWolfTeamCity.Core;
using BadWolfTeamCity.Kit.Abstractions;
using BadWolfTeamCity.KitBuilder.TestPlugin;
using Xunit;

namespace BadWolfTeamCity.Core.Tests;

public sealed class KitIntegrationTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }

    private sealed class ProgressCollector : IProgress<string>
    {
        public string? Message { get; private set; }
        public void Report(string value) => Message = value;
    }

    [Fact]
    public void MissingProviderDoesNotPreventApplicationStartup()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "BadWolfTeamCity.KitBuilder.dll");
        var result = KitBuilderLoader.Load(path);
        Assert.Null(result.Builder);
        Assert.Contains("optional kit builder", result.UnavailableReason);
    }

    [Fact]
    public void InvalidProviderIsReportedInsteadOfThrowing()
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "not a .NET assembly");
            var result = KitBuilderLoader.Load(file);
            Assert.Null(result.Builder);
            Assert.Contains("Could not load", result.UnavailableReason);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task LoadsSeparateAssemblyWithSharedContractAndPassesSelectedRelease()
    {
        var result = KitBuilderLoader.Load(typeof(FixtureBuilder).Assembly.Location);
        Assert.NotNull(result.Builder);
        Assert.Null(result.UnavailableReason);
        Assert.NotSame(typeof(FixtureBuilder).Assembly, result.Builder.GetType().Assembly);
        using var client = new TeamCityClient("https://example.test", "fake-token",
            new Handler(_ => throw new InvalidOperationException("Unexpected HTTP request")));
        var context = new KitBuildContext(new("https://example.test/", 42, "App", "Application",
            "1.2.3.4", "12#abc#1.2.3.4", "main", "abc", "SUCCESS", "finished"),
            new(Guid.NewGuid(), "Example configuration", "", "", ""),
            new KitArtifactSource(client, 42, CancellationToken.None));
        var progress = new ProgressCollector();
        var prepared = await result.Builder.BuildAsync(context, progress, CancellationToken.None);
        Assert.Equal(@"C:\test\kit.zip", prepared?.KitLocation);
        Assert.Equal("Example configuration", progress.Message);
        Assert.Equal(new KitPublicationInfo("fixture", "1.2.3.5"), prepared!.Publication);
        var publisher = Assert.IsAssignableFrom<IKitPublisher>(result.Builder);
        var published = await publisher.PublishAsync(
            new KitPublishContext(prepared.KitLocation, prepared.Publication, context.Build, context.Release),
            progress, CancellationToken.None);
        Assert.Equal(@"C:\test\published", published?.KitDirectory);
        Assert.Equal("1.2.3.5", progress.Message);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            result.Builder.BuildAsync(context, progress, new CancellationToken(true)));
    }

    [Fact]
    public async Task EnumeratesNestedArtifactsAndDownloadsOnlyThroughTheSelectedBuild()
    {
        var requests = new List<string>();
        using var client = new TeamCityClient("https://example.test", "fake-token", new Handler(req =>
        {
            Assert.Equal("fake-token", req.Headers.Authorization!.Parameter);
            var path = req.RequestUri!.AbsolutePath;
            requests.Add(path);
            if (path == "/app/rest/builds/id:42/artifacts/content/output/kit.zip")
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) };
            var xml = path switch
            {
                "/app/rest/builds/id:42/artifacts" =>
                    """<files><file name="output"><children href="/app/rest/builds/id:42/artifacts/children/output"/></file></files>""",
                "/app/rest/builds/id:42/artifacts/children/output" =>
                    """<files><file name="kit.zip" size="3"><content href="/app/rest/builds/id:42/artifacts/content/output/kit.zip"/></file></files>""",
                _ => throw new InvalidOperationException("Unexpected request")
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(xml, Encoding.UTF8, "application/xml") };
        }));
        using var operation = new CancellationTokenSource();
        var artifacts = new KitArtifactSource(client, 42, operation.Token);
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var folder = Assert.Single(await artifacts.ListAsync());
            Assert.True(folder.CanBrowse);
            Assert.False(folder.CanDownload);
            var file = Assert.Single(await artifacts.ListAsync(folder.Id));
            Assert.True(file.CanDownload);
            var destination = Path.Combine(directory.FullName, "kit.zip");
            await artifacts.DownloadAsync(file.Id, destination);
            Assert.Equal(new byte[] { 1, 2, 3 }, await File.ReadAllBytesAsync(destination));
            await Assert.ThrowsAsync<ArgumentException>(() =>
                artifacts.DownloadAsync("unknown", destination));
            await Assert.ThrowsAsync<ArgumentException>(() => artifacts.ListAsync(file.Id));
            operation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => artifacts.ListAsync());
            Assert.Equal(3, requests.Count);
        }
        finally { directory.Delete(recursive: true); }
    }
}
