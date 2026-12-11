namespace BadWolfTeamCity.Core;

/// <summary>Keep an explicitly requested build visible without duplicating history rows.</summary>
public static class BuildHistoryRows
{
    public static IReadOnlyList<TeamCityBuild> Include(IReadOnlyList<TeamCityBuild> rows, TeamCityBuild? requested) =>
        requested is not null && rows.All(b => b.Id != requested.Id)
            ? rows.Append(requested).ToArray()
            : rows;

    public static TeamCityBuild[] TakeRecent(IEnumerable<TeamCityBuild> builds, int count, long? pinnedBuildId)
    {
        var sorted = builds.OrderByDescending(b => b.Id).ToArray();
        var recent = sorted.Take(count).ToArray();
        if (pinnedBuildId is not long id || recent.Any(b => b.Id == id)) return recent;
        var pinned = sorted.FirstOrDefault(b => b.Id == id);
        return pinned is null ? recent : recent.Append(pinned).ToArray();
    }
}
