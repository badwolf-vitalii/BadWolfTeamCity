using System.Net;
using System.Text;
using BadWolfTeamCity.Core;
using Xunit;

namespace BadWolfTeamCity.Core.Tests;

public sealed class ArtifactTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(respond(request));
    }

    [Theory]
    [InlineData("12#abc123#1.2.3", "1.2.3")]
    [InlineData("12#abc123#2.8.1-release.575", "2.8.1.575")]
    [InlineData("12#abc123#2.8.1-master-2-8-1.575", "2.8.1.575")]
    [InlineData("12#abc123#2.2.0-master-atm-mifareul.280", "2.2.0.280")]
    [InlineData("12#abc123#2.8.1.575", "2.8.1.575")]
    [InlineData("12#abc123#2.8.1-feature.some-branch.19", "2.8.1.19")]
    [InlineData("12#abc123#2.8.1-preview", "")]
    [InlineData("12#abc123#custom-build.42", "")]
    [InlineData("12#abc123#%build.number%", "")]
    [InlineData("12#abc123#2.8.1-master.", "")]
    [InlineData("12#abc123#", "")]
    [InlineData("12#abc123", "")]
    [InlineData("N/A", "")]
    [InlineData("12#abc123# 2.8.1.575 ", "2.8.1.575")]
    [InlineData("2.8.1-release.575", "2.8.1.575")]
    [InlineData("12#1.2.3", "1.2.3")]
    [InlineData("12", "")]
    [InlineData("", "")]
    public void VersionUsesFinalSegmentWithoutBranchLabel(string number, string expected)
    {
        var build = new TeamCityBuild(42, "App", "Application", number, "", "", "", null, null, null, "");
        Assert.Equal(expected, build.Version);
        Assert.Equal(number, build.Number);
    }

    [Fact]
    public async Task ListsArtifactsAndNavigatesFolders()
    {
        var calls = 0;
        using var client = new TeamCityClient("https://example.test/ci", "fake-token", new FakeHandler(req =>
        {
            Assert.Equal("fake-token", req.Headers.Authorization!.Parameter);
            Assert.Contains("file(name,fullName,size,content(href),children(href))",
                Uri.UnescapeDataString(req.RequestUri!.Query));
            var body = ++calls == 1
                ? """
                  <files count="2">
                    <file name="package.zip" size="123"><content href="/ci/app/rest/builds/id:42/artifacts/content/package.zip"/><children href="/ci/app/rest/builds/id:42/artifacts/children/package.zip"/></file>
                    <file name="output"><children href="/ci/app/rest/builds/id:42/artifacts/children/output"/></file>
                  </files>
                  """
                : """
                  <files count="1"><file name="app.exe" fullName="app.exe" size="5"><content href="/ci/app/rest/builds/id:42/artifacts/content/output/app.exe"/></file></files>
                  """;
            Assert.Equal(calls == 1 ? "/ci/app/rest/builds/id:42/artifacts" :
                "/ci/app/rest/builds/id:42/artifacts/children/output", req.RequestUri.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/xml")
            };
        }));
        var items = await client.GetArtifactsAsync(42);
        Assert.Equal(2, items.Count);
        Assert.Equal("output", items[0].Name);
        Assert.True(items[0].CanBrowse);
        Assert.False(items[0].CanDownload);
        Assert.True(items[1].CanDownload);
        Assert.True(items[1].CanBrowse);
        Assert.Equal(123L, items[1].Size);
        var child = Assert.Single(await client.GetArtifactsAsync(42, items[0].ChildrenHref));
        Assert.Equal("app.exe", child.Name);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task EmptyArtifactListDoesNotAdvertiseKit()
    {
        var calls = 0;
        using var client = new TeamCityClient("https://example.test", "fake-token",
            new FakeHandler(req =>
            {
                calls++;
                Assert.Equal("/app/rest/builds/id:42/artifacts", req.RequestUri!.AbsolutePath);
                return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent("<files count=\"0\"/>", Encoding.UTF8, "application/xml") };
            }));
        Assert.False(await client.HasDownloadableArtifactsAsync(42));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task DirectArtifactIsDetectedWithoutDownloading()
    {
        var calls = 0;
        using var client = new TeamCityClient("https://example.test", "fake-token", new FakeHandler(req =>
        {
            calls++;
            Assert.Equal("/app/rest/builds/id:42/artifacts", req.RequestUri!.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    <files><file name="kit.zip"><content href="/app/rest/builds/id:42/artifacts/content/kit.zip"/></file></files>
                    """, Encoding.UTF8, "application/xml")
            };
        }));
        Assert.True(await client.HasDownloadableArtifactsAsync(42));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NestedArtifactFoldersMustContainAnActualFile(bool containsFile)
    {
        var calls = 0;
        using var client = new TeamCityClient("https://example.test", "fake-token", new FakeHandler(req =>
        {
            calls++;
            var path = req.RequestUri!.AbsolutePath;
            var body = path switch
            {
                "/app/rest/builds/id:42/artifacts" =>
                    """<files><file name="output"><children href="/app/rest/builds/id:42/artifacts/children/output"/></file></files>""",
                "/app/rest/builds/id:42/artifacts/children/output" => containsFile
                    ? """<files><file name="app.exe"><content href="/app/rest/builds/id:42/artifacts/content/output/app.exe"/></file></files>"""
                    : "<files/>",
                _ => throw new InvalidOperationException("Unexpected artifact request")
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(body, Encoding.UTF8, "application/xml") };
        }));
        Assert.Equal(containsFile, await client.HasDownloadableArtifactsAsync(42));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task ArtifactProbeDoesNotFollowForeignLinks()
    {
        var calls = 0;
        using var client = new TeamCityClient("https://example.test", "fake-token", new FakeHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    <files><file name="other"><children href="https://other.example.test/app/rest/builds/id:42/artifacts/children/other"/></file></files>
                    """, Encoding.UTF8, "application/xml")
            };
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.HasDownloadableArtifactsAsync(42));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task ArtifactProbeHonorsCancellationBeforeSendingRequest()
    {
        using var client = new TeamCityClient("https://example.test", "fake-token",
            new FakeHandler(_ => throw new InvalidOperationException("Unexpected request")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.HasDownloadableArtifactsAsync(42, new CancellationToken(true)));
    }

    [Theory]
    [InlineData("https://other.example.test/app/rest/builds/id:42/artifacts/content/file.zip")]
    [InlineData("/app/rest/builds/id:43/artifacts/content/file.zip")]
    [InlineData("/app/rest/builds/id:42/artifacts/../properties")]
    public async Task RejectsArtifactLinksOutsideSelectedBuild(string href)
    {
        using var client = new TeamCityClient("https://example.test", "fake-token",
            new FakeHandler(_ => throw new InvalidOperationException("Unexpected HTTP request")));
        var artifact = new TeamCityArtifact("file.zip", null, href, null);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.DownloadArtifactAsync(42, artifact, "unused.zip"));
        Assert.Contains("outside", ex.Message);
    }

    [Fact]
    public async Task DownloadsLargeArtifactWithoutBufferingEntireResponse()
    {
        // Larger than the client's metadata-response buffer limit.
        var data = new byte[17_000_000];
        data[0] = 23;
        data[^1] = 42;
        using var client = new TeamCityClient("https://example.test", "fake-token", new FakeHandler(req =>
        {
            Assert.Equal("https://example.test/app/rest/builds/id:42/artifacts/content/my%20file.zip",
                req.RequestUri!.AbsoluteUri);
            Assert.Equal("fake-token", req.Headers.Authorization!.Parameter);
            Assert.Contains(req.Headers.Accept, a => a.MediaType == "*/*");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        }));
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var destination = Path.Combine(directory.FullName, "my file.zip");
            var artifact = new TeamCityArtifact("my file.zip", data.LongLength,
                "/app/rest/builds/id:42/artifacts/content/my%20file.zip", null);
            await client.DownloadArtifactAsync(42, artifact, destination);
            Assert.Equal(data, await File.ReadAllBytesAsync(destination));
            Assert.Single(directory.GetFiles());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task IncompleteDownloadPreservesExistingDestinationAndRemovesPartialFile()
    {
        using var client = new TeamCityClient("https://example.test", "fake-token", new FakeHandler(_ =>
        {
            var content = new ByteArrayContent(new byte[] { 1, 2, 3 });
            content.Headers.ContentLength = 100;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        }));
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var destination = Path.Combine(directory.FullName, "file.zip");
            await File.WriteAllTextAsync(destination, "existing");
            var artifact = new TeamCityArtifact("file.zip", 100, "/app/rest/builds/id:42/artifacts/content/file.zip", null);
            await Assert.ThrowsAsync<EndOfStreamException>(() => client.DownloadArtifactAsync(42, artifact, destination));
            Assert.Equal("existing", await File.ReadAllTextAsync(destination));
            Assert.Single(directory.GetFiles());
        }
        finally { directory.Delete(recursive: true); }
    }

    private sealed class InlineProgress(Action<ArtifactDownloadProgress> report) : IProgress<ArtifactDownloadProgress>
    {
        public void Report(ArtifactDownloadProgress value) => report(value);
    }

    [Fact]
    public async Task CancelledDownloadRemovesPartialFile()
    {
        using var cancellation = new CancellationTokenSource();
        using var client = new TeamCityClient("https://example.test", "fake-token",
            new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[1024])
            }));
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var artifact = new TeamCityArtifact("file.zip", 1024, "/app/rest/builds/id:42/artifacts/content/file.zip", null);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.DownloadArtifactAsync(
                42, artifact, Path.Combine(directory.FullName, "file.zip"),
                new InlineProgress(_ => cancellation.Cancel()), cancellation.Token));
            Assert.Empty(directory.GetFiles());
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task RejectsLoginPageInsteadOfBinaryArtifact()
    {
        using var client = new TeamCityClient("https://example.test", "fake-token", new FakeHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html>Login</html>", Encoding.UTF8, "text/html")
            }));
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var artifact = new TeamCityArtifact("file.zip", null, "/app/rest/builds/id:42/artifacts/content/file.zip", null);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                client.DownloadArtifactAsync(42, artifact, Path.Combine(directory.FullName, "file.zip")));
            Assert.Empty(directory.GetFiles());
        }
        finally { directory.Delete(recursive: true); }
    }
}
