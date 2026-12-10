using System.Net;
using System.Text;
using BadWolfTeamCity.Core;
using Xunit;

namespace BadWolfTeamCity.Core.Tests;

public sealed class TeamCityClientTests
{
    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(respond(request));
    }

    private static HttpResponseMessage Xml(string value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(value, Encoding.UTF8, "application/xml")
    };

    [Theory]
    [InlineData("http://example.test")]
    [InlineData("https://user:pass@example.test")]
    [InlineData("https://example.test/?q=1")]
    [InlineData("https://example.test/#fragment")]
    [InlineData("not a url")]
    public void RejectsUnsafeServer(string input) =>
        Assert.Throws<ArgumentException>(() => TeamCityClient.NormalizeServer(input));

    [Fact]
    public async Task ReadsVersionUsingBearerAndContextPath()
    {
        using var client = new TeamCityClient("https://example.test/ci", "fake-token", new FakeHandler(req =>
        {
            Assert.Equal("https://example.test/ci/app/rest/server?fields=version", req.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer", req.Headers.Authorization!.Scheme);
            Assert.Equal("fake-token", req.Headers.Authorization.Parameter);
            return Xml("<server version=\"2025.1\"/>");
        }));
        Assert.Equal("2025.1", await client.GetVersionAsync());
        Assert.Equal("https://example.test/ci/viewLog.html?buildId=42", client.BuildPage(42).AbsoluteUri);
    }

    [Fact]
    public async Task ProjectsIncludeHierarchyAndPagination()
    {
        var count = 0;
        using var client = new TeamCityClient("https://example.test", "fake-token", new FakeHandler(req =>
        {
            count++;
            return count == 1
                ? Xml("<projects nextHref=\"/app/rest/projects?start=2\"><project id=\"_Root\" name=\"Root\"/><project id=\"P\" name=\"Parent\" parentProjectId=\"_Root\"/></projects>")
                : Xml("<projects><project id=\"C\" name=\"Child\" parentProjectId=\"P\"/></projects>");
        }));
        var projects = await client.GetProjectsAsync();
        Assert.Equal(2, projects.Count);
        Assert.Equal("Parent / Child", projects.Single(p => p.Id == "C").DisplayName);
        Assert.Equal(2, count);
    }

    [Fact]
    public async Task RejectsExternalPaginationBeforeSendingToken()
    {
        var count = 0;
        using var client = new TeamCityClient("https://example.test", "fake-token", new FakeHandler(_ =>
        {
            count++;
            return Xml("<projects nextHref=\"https://other.example.test/app/rest/projects\"/>");
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetProjectsAsync());
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ReadsConfigurations()
    {
        using var client = new TeamCityClient("https://example.test", "fake-token", new FakeHandler(req =>
        {
            Assert.Equal("/app/rest/projects/id:Project_1/buildTypes", req.RequestUri!.AbsolutePath);
            return Xml("<buildTypes><buildType id=\"App\" name=\"Application\"/></buildTypes>");
        }));
        var item = Assert.Single(await client.GetConfigurationsAsync("Project_1"));
        Assert.Equal("App", item.Id);
        Assert.Equal("Application", item.Name);
    }

    [Theory]
    [InlineData(null, "affectedProject:(id:Project_1)")]
    [InlineData("App", "buildType:(id:App)")]
    public async Task HistoryRequestsAllBranchesAndParsesBuilds(string? configuration, string scope)
    {
        using var client = new TeamCityClient("https://example.test", "fake-token", new FakeHandler(req =>
        {
            var query = Uri.UnescapeDataString(req.RequestUri!.Query);
            Assert.Contains(scope, query);
            Assert.Contains("defaultFilter:false", query);
            Assert.Contains("branch:default:any", query);
            Assert.Contains("count:25", query);
            return Xml("""
                <builds>
                  <build id="42" buildTypeId="App" number="12#abc123#1.2.3" branchName="release" status="SUCCESS" state="finished">
                    <buildType name="Application"/>
                    <finishDate>20250102T102030+0100</finishDate>
                    <revisions><revision version="abc123"/></revisions>
                  </build>
                  <build id="43" buildTypeId="App" state="queued"/>
                </builds>
                """);
        }));
        var builds = await client.GetBuildsAsync("Project_1", configuration, 25);
        Assert.Equal(2, builds.Count);
        Assert.Equal("1.2.3", builds[0].Version);
        Assert.Equal("Application", builds[0].Configuration);
        Assert.Equal("abc123", builds[0].Revision);
        Assert.Equal(new DateTimeOffset(2025, 1, 2, 10, 20, 30, TimeSpan.FromHours(1)), builds[0].Finished);
        Assert.Equal("SUCCESS", builds[0].DisplayStatus);
        Assert.Equal("queued", builds[1].DisplayStatus);
        Assert.Null(builds[1].Finished);
    }

    [Fact]
    public async Task UnauthorizedHasHelpfulMessage()
    {
        using var client = new TeamCityClient("https://example.test", "fake-token",
            new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetVersionAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.Contains("token", error.Message);
    }

    [Fact]
    public async Task RejectsRedirects()
    {
        using var client = new TeamCityClient("https://example.test", "fake-token",
            new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Found)));
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetVersionAsync());
    }

    [Fact]
    public async Task RejectsDtd()
    {
        using var client = new TeamCityClient("https://example.test", "fake-token",
            new FakeHandler(_ => Xml("<!DOCTYPE server [<!ENTITY x 'unsafe'>]><server version=\"&x;\"/>")));
        await Assert.ThrowsAsync<System.Xml.XmlException>(() => client.GetVersionAsync());
    }
}
