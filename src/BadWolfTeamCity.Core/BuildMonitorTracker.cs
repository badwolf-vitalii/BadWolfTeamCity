namespace BadWolfTeamCity.Core;

public enum BuildEventKind { Started, Finished }

public sealed record BuildEvent(BuildEventKind Kind, TeamCityBuild Build, DateTimeOffset OccurredUtc)
{
    public string Title => Kind == BuildEventKind.Started ? "Build started" :
        Build.Status.Equals("SUCCESS", StringComparison.OrdinalIgnoreCase) ? "Build succeeded" :
        Build.Status.Equals("FAILURE", StringComparison.OrdinalIgnoreCase) ? "Build failed" :
        Build.Status.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase) ? "Build cancelled" : "Build finished";

    public string Details => string.IsNullOrEmpty(Build.Version)
        ? $"Build ID: {Build.Id} · Version not available"
        : $"Version: {Build.Version} · Build ID: {Build.Id}";
}

/// <summary>Session-scoped lifecycle tracking. IDs, not mutable build numbers, identify events.</summary>
public sealed class BuildMonitorTracker
{
    private static readonly TimeSpan Overlap = TimeSpan.FromMinutes(2);
    private readonly HashSet<long> _started = [];
    private readonly HashSet<long> _finished = [];
    private DateTimeOffset? _baseline;
    public DateTimeOffset? LastSuccessfulPollUtc { get; private set; }

    public DateTimeOffset FinishedSince(DateTimeOffset now) =>
        (LastSuccessfulPollUtc ?? now) - Overlap;

    public IReadOnlyList<BuildEvent> Observe(IEnumerable<TeamCityBuild> builds, DateTimeOffset pollStartedUtc)
    {
        var rows = builds.GroupBy(b => b.Id).Select(g =>
            g.LastOrDefault(b => b.State == "finished") ?? g.Last()).ToArray();
        if (_baseline is null)
        {
            // Existing running builds are tracked for their completion, but do
            // not generate historical start/finish alerts on first connection.
            _baseline = pollStartedUtc;
            foreach (var build in rows)
            {
                if (build.State == "running") _started.Add(build.Id);
                else if (build.State == "finished") _finished.Add(build.Id);
            }
            LastSuccessfulPollUtc = pollStartedUtc;
            return [];
        }

        var events = new List<BuildEvent>();
        foreach (var build in rows)
        {
            if (_finished.Contains(build.Id)) continue;
            if (build.State == "running")
            {
                if (_started.Add(build.Id))
                    events.Add(new(BuildEventKind.Started, build, build.Started ?? pollStartedUtc));
            }
            else if (build.State == "finished")
            {
                // A short build may start and finish between two polls.
                // A cancellation before the build actually started has no start event.
                var wasRunning = _started.Contains(build.Id);
                if (!wasRunning && build.Started is { } started && started >= _baseline.Value)
                {
                    _started.Add(build.Id);
                    events.Add(new(BuildEventKind.Started, build, started));
                }
                _finished.Add(build.Id);
                if (wasRunning || build.Finished is null || build.Finished >= _baseline.Value)
                    events.Add(new(BuildEventKind.Finished, build, build.Finished ?? pollStartedUtc));
            }
        }
        // Never infer completion from an absent running build: it may have
        // disappeared temporarily or been removed from the server.
        LastSuccessfulPollUtc = pollStartedUtc;
        return events.OrderBy(e => e.OccurredUtc).ThenBy(e => e.Kind).ToArray();
    }
}
