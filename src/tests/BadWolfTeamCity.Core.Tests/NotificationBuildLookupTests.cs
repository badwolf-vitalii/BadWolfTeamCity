using System.Net;
using System.Text;
using BadWolfTeamCity.Core;
using Xunit;

namespace BadWolfTeamCity.Core.Tests;

public sealed class NotificationBuildLookupTests
{
    [Fact]
    public async Task FetchesExactBuildByStableIdWithoutHistoryOrBranchFilters()
    {
        using var client = new TeamCityClient("https://example.test/ci", "fake-token", new Handler(request =>
        {
            Assert.Equal("/ci/app/rest/builds/id:42", request.RequestUri!.AbsolutePath);
            Assert.Equal("fake-token", request.Headers.Authorization!.Parameter);
            var query = Uri.UnescapeDataString(request.RequestUri.Query);
            Assert.StartsWith("?fields=id,buildTypeId,buildType(name),number", query);
            Assert.DoesNotContain("count:", query);
            return Xml("""<build id="42" buildTypeId="App" number="2.3.4" branchName="old-branch" state="finished" status="SUCCESS"><buildType name="Application"/></build>""");
        }));
        var build = await client.GetBuildAsync(42);
        Assert.Equal(42L, build.Id);
        Assert.Equal("Application", build.Configuration);
        Assert.Equal("old-branch", build.Branch);
        Assert.Equal("finished", build.State);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.GetBuildAsync(0));
    }

    [Fact]
    public async Task RejectsMismatchedBuildResponse()
    {
        using var client = new TeamCityClient("https://example.test", "fake-token", new Handler(_ =>
            Xml("""<build id="43" buildTypeId="App"/>""")));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.GetBuildAsync(42));
    }

    private static HttpResponseMessage Xml(string value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/xml") };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }
}
