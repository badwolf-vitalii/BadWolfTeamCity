namespace BadWolfTeamCity.Core;

/// <summary>A named release configuration associated with one TeamCity build.</summary>
public sealed record BuildRelease(Guid Id, string Configuration, ReleaseLinks Links)
{
    public BuildRelease Normalize()
    {
        if (Id == Guid.Empty) throw new ArgumentException("A release must have a valid ID.");
        var name = (Configuration ?? "").Trim();
        if (name.Length == 0 || name.Any(char.IsControl))
            throw new ArgumentException("Enter a configuration name for each release.");
        ArgumentNullException.ThrowIfNull(Links);
        return this with { Configuration = name, Links = Links.Normalize() };
    }
}
