using BadWolfTeamCity.Core;
using Xunit;

namespace BadWolfTeamCity.Core.Tests;

public sealed class BuildHistoryRowsTests
{
    private static TeamCityBuild Build(long id, string state = "finished") =>
        new(id, "App", "Application", "2.3.4", "main", "SUCCESS", state, null, null, null, "");

    [Fact]
    public void NotificationIncludesOlderBuildWithoutDuplicatingOrReplacingNewerState()
    {
        var recent = new[] { Build(200), Build(199) };
        var requested = Build(42);
        var rows = BuildHistoryRows.Include(recent, requested);
        Assert.Equal(new long[] { 200, 199, 42 }, rows.Select(b => b.Id));
        Assert.Same(recent, BuildHistoryRows.Include(recent, Build(199, "running")));
        Assert.Same(recent, BuildHistoryRows.Include(recent, null));
    }

    [Fact]
    public void MonitorKeepsPinnedOlderBuildUntilExplicitRefresh()
    {
        var rows = new[] { Build(202), Build(201), Build(200), Build(42) };
        Assert.Equal(new long[] { 202, 201, 42 }, BuildHistoryRows.TakeRecent(rows, 2, 42).Select(b => b.Id));
        Assert.Equal(new long[] { 202, 201 }, BuildHistoryRows.TakeRecent(rows, 2, 201).Select(b => b.Id));
        Assert.Equal(new long[] { 202, 201 }, BuildHistoryRows.TakeRecent(rows, 2, null).Select(b => b.Id));
        Assert.Equal(new long[] { 202, 201 }, BuildHistoryRows.TakeRecent(rows, 2, 99).Select(b => b.Id));
    }
}
