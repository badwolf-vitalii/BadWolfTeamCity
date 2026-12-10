namespace BadWolfTeamCity.Core;

/// <summary>Portable, non-secret configuration. Never add credentials to this record.</summary>
public sealed record ClientSettings
{
    public string Server { get; init; } = "";
    public string? ProjectId { get; init; }
    public string? ConfigurationId { get; init; }
    public int HistorySize { get; init; } = 100;
    public bool DarkTheme { get; init; }
    public string? ReleaseDatabasePath { get; init; }
    public bool ReleaseDatabaseReadOnly { get; init; }
}
