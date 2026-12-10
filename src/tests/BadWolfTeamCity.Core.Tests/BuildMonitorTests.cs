using System.Net;
using System.Text;
using BadWolfTeamCity.Core;
using Xunit;

namespace BadWolfTeamCity.Core.Tests;

public sealed class BuildMonitorTests
{
    private static readonly DateTimeOffset T = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static TeamCityBuild Build(long id, string state, DateTimeOffset? started, DateTimeOffset? finished = null,
        string number = "12", string status = "SUCCESS") =>
        new(id, "App", "Application", number, "main", status, state, null, started, finished, "");

    [Fact]
    public void InitialSnapshotIsSilentButRunningBuildCompletesOnce()
    {
        var tracker = new BuildMonitorTracker();
        Assert.Empty(tracker.Observe([Build(1, "finished", T.AddMinutes(-3), T.AddMinutes(-1)),
            Build(2, "running", T.AddMinutes(-1))], T));
        var finished = Build(2, "finished", T.AddMinutes(-1), T.AddSeconds(5), "12#abc#1.2.3-master.42");
        var change = Assert.Single(tracker.Observe([finished], T.AddSeconds(30)));
        Assert.Equal(BuildEventKind.Finished, change.Kind);
        Assert.Equal("1.2.3.42", change.Build.Version);
        Assert.Empty(tracker.Observe([finished], T.AddMinutes(1)));
    }

    [Fact]
    public void MutableNumberDoesNotDuplicateStartAndFinalVersionIsUsed()
    {
        var tracker = new BuildMonitorTracker();
        tracker.Observe([], T);
        var running = Build(3, "running", T.AddSeconds(1), number: "%build.number%");
        var started = Assert.Single(tracker.Observe([running], T.AddSeconds(30)));
        Assert.Equal(BuildEventKind.Started, started.Kind);
        Assert.Empty(started.Build.Version);
        var updated = running with { Number = "14#abc#2.8.1-master-2-8-1.575" };
        Assert.Empty(tracker.Observe([updated], T.AddMinutes(1)));
        var finished = updated with { State = "finished", Finished = T.AddSeconds(75), Status = "FAILURE" };
        var change = Assert.Single(tracker.Observe([finished], T.AddSeconds(90)));
        Assert.Equal("Build failed", change.Title);
        Assert.Equal("2.8.1.575", change.Build.Version);
        Assert.Empty(tracker.Observe([running, finished], T.AddMinutes(2)));
    }

    [Fact]
    public void ShortBuildProducesStartAndFinishEvenWhenNeverSeenRunning()
    {
        var tracker = new BuildMonitorTracker();
        tracker.Observe([], T);
        var shortBuild = Build(5, "finished", T.AddSeconds(1), T.AddSeconds(10), "1.2.3");
        var events = tracker.Observe([shortBuild], T.AddSeconds(30));
        Assert.Equal(new[] { BuildEventKind.Started, BuildEventKind.Finished }, events.Select(e => e.Kind));
        Assert.Empty(tracker.Observe([shortBuild], T.AddMinutes(1)));
    }

    [Fact]
    public void DisappearanceDoesNotImplyCompletionAndOlderFinishDoesNotNotify()
    {
        var tracker = new BuildMonitorTracker();
        tracker.Observe([Build(1, "running", T.AddMinutes(-1))], T);
        Assert.Empty(tracker.Observe([], T.AddSeconds(30)));
        Assert.Empty(tracker.Observe([Build(2, "finished", T.AddMinutes(-5), T.AddMinutes(-2))], T.AddMinutes(1)));
        var change = Assert.Single(tracker.Observe([Build(1, "finished", T.AddMinutes(-1), T.AddMinutes(1))],
            T.AddSeconds(90)));
        Assert.Equal(BuildEventKind.Finished, change.Kind);
    }

    [Fact]
    public void CancellationBeforeStartProducesOnlyFinish()
    {
        var tracker = new BuildMonitorTracker();
        tracker.Observe([], T);
        var change = Assert.Single(tracker.Observe([Build(8, "finished", null, T.AddSeconds(5), status: "UNKNOWN")],
            T.AddSeconds(30)));
        Assert.Equal(BuildEventKind.Finished, change.Kind);
        Assert.Equal("Build cancelled", change.Title);
    }

    [Fact]
    public void FailedPollDoesNotAdvanceCursorAndSuccessfulPollUsesOverlap()
    {
        var tracker = new BuildMonitorTracker();
        Assert.Equal(T.AddMinutes(-2), tracker.FinishedSince(T));
        tracker.Observe([], T);
        Assert.Equal(T.AddMinutes(-2), tracker.FinishedSince(T.AddMinutes(10)));
        tracker.Observe([], T.AddMinutes(10));
        Assert.Equal(T.AddMinutes(8), tracker.FinishedSince(T.AddMinutes(11)));
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(respond(request));
    }
    private static HttpResponseMessage Xml(string value) => new(HttpStatusCode.OK)
    { Content = new StringContent(value, Encoding.UTF8, "application/xml") };

    [Fact]
    public async Task MonitorQueriesRunningAndRecentFinishesWithPagination()
    {
        var call = 0;
        using var client = new TeamCityClient("https://example.test/ci", "fake-token", new Handler(req =>
        {
            call++;
            var query = Uri.UnescapeDataString(req.RequestUri!.Query);
            Assert.Equal("fake-token", req.Headers.Authorization!.Parameter);
            if (call == 1)
            {
                Assert.Contains("affectedProject:(id:P)", query);
                Assert.Contains("state:running", query);
                Assert.Contains("branch:default:any", query);
                return Xml("""
                    <builds nextHref="/ci/app/rest/builds?start=200">
                      <build id="42" buildTypeId="App" state="running" number="12"/>
                    </builds>
                    """);
            }
            if (call == 2)
            {
                Assert.Contains("start=200", query);
                return Xml("<builds><build id=\"43\" buildTypeId=\"App\" state=\"running\" number=\"13\"/></builds>");
            }
            Assert.Contains("state:finished", query);
            Assert.Contains("finishDate:(date:20260101T120000+0000,condition:after)", query);
            return Xml("""
                <builds>
                  <build id="42" buildTypeId="App" state="finished" status="SUCCESS" number="12#abc#1.2.3.4"/>
                </builds>
                """);
        }));
        var rows = await client.GetMonitorBuildsAsync("P", T);
        Assert.Equal(3, call);
        Assert.Equal(2, rows.Count);
        Assert.Equal("finished", rows.Single(b => b.Id == 42).State);
        Assert.Equal("1.2.3.4", rows.Single(b => b.Id == 42).Version);
        Assert.Equal("running", rows.Single(b => b.Id == 43).State);
    }
}
