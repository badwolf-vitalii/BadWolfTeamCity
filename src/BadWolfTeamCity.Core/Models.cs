using System.Text.RegularExpressions;

namespace BadWolfTeamCity.Core;

public sealed record TeamCityProject(string Id, string Name, string? ParentId)
{
    public string DisplayName { get; init; } = Name;
}

public sealed record BuildConfiguration(string Id, string Name);

public sealed record TeamCityBuild(
    long Id, string ConfigurationId, string Configuration, string Number,
    string Branch, string Status, string State, DateTimeOffset? Queued,
    DateTimeOffset? Started, DateTimeOffset? Finished, string Revision)
{
    // Populated from local release metadata; null means the database could not be read.
    public int? ReleaseCount { get; init; }
    public bool HasReleases => ReleaseCount > 0;
    public DateTime? FinishedLocal => Finished?.LocalDateTime;
    public string DisplayStatus => State == "finished" ? Status :
        string.IsNullOrEmpty(State) ? Status : State;
    private static readonly Regex BranchVersion = new(
        @"\A(?<base>[0-9]+\.[0-9]+\.[0-9]+)-[A-Za-z0-9][A-Za-z0-9._-]*\.(?<build>[0-9]+)\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    public string Version
    {
        get
        {
            var raw = Number[(Number.LastIndexOf('#') + 1)..];
            // GitVersion-style branch labels sit between the base version
            // and the final numeric build counter. Keep other formats intact.
            var match = BranchVersion.Match(raw);
            return match.Success ? match.Groups["base"].Value + "." + match.Groups["build"].Value : raw;
        }
    }
}

public sealed record TeamCityArtifact(string Name, long? Size, string? ContentHref, string? ChildrenHref)
{
    public bool CanDownload => !string.IsNullOrEmpty(ContentHref);
    public bool CanBrowse => !string.IsNullOrEmpty(ChildrenHref);
    public string Kind => CanDownload ? "File" : "Folder";
    public string SizeText => Size is long bytes ? $"{bytes:N0}" : "";
}

public sealed record ArtifactDownloadProgress(long BytesReceived, long? TotalBytes);
