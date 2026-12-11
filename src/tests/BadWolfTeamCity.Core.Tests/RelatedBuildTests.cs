using System.Net;
using System.Text;
using BadWolfTeamCity.Core;
using Xunit;

namespace BadWolfTeamCity.Core.Tests;

public sealed class RelatedBuildTests
{
    [Fact]
    public async Task RelatedBuildPageAndArtifactServiceStayScopedToRequestedConfigurationAndBuild()
    {
        using var client = new TeamCityClient("https://example.test/ci", "fake-token", new Handler(request =>
        {
            Assert.Equal("fake-token", request.Headers.Authorization!.Parameter);
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/ci/app/rest/builds")
            {
                Assert.Contains("buildType:(id:Server),defaultFilter:false,branch:default:any,state:finished,start:20,count:30", Uri.UnescapeDataString(uri.Query));
                return Xml("""
                    <builds><build id="42" buildTypeId="Server" number="353#abc#2.3.430" branchName="master" state="finished" status="SUCCESS"><buildType name="Server"/></build></builds>
                    """);
            }
            Assert.Equal("/ci/app/rest/builds/id:42/artifacts", uri.AbsolutePath);
            return Xml("""
                <files><file name="server.zip" size="123"><content href="/ci/app/rest/builds/id:42/artifacts/content/server.zip"/></file></files>
                """);
        }));
        var source = new KitRelatedBuildSource(client, CancellationToken.None);
        var related = Assert.Single(await source.ListFinishedAsync("Server", 20, 30));
        Assert.Equal(42L, related.Build.Id);
        Assert.Equal("2.3.430", related.Build.Version);
        Assert.Equal("server.zip", Assert.Single(await related.Artifacts.ListAsync()).Name);
        await Assert.ThrowsAsync<ArgumentException>(() => source.ListFinishedAsync("Server,invalid", 0, 30));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new KitRelatedBuildSource(client, new CancellationToken(true)).ListFinishedAsync("Server", 0, 30));
    }

    private static HttpResponseMessage Xml(string value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/xml") };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }
}
