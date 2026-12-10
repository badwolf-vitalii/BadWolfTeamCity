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
    public DateTime? FinishedLocal => Finished?.LocalDateTime;
    public string DisplayStatus => State == "finished" ? Status :
        string.IsNullOrEmpty(State) ? Status : State;
    public string Version => Number.Contains('#') ? Number.Split('#')[^1] : Number;
}
