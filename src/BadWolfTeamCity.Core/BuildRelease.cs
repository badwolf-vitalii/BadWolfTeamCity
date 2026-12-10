using BadWolfTeamCity.Kit.Abstractions;

namespace BadWolfTeamCity.Core;

/// <summary>A named release configuration associated with one TeamCity build.</summary>
public sealed record BuildRelease(Guid Id, string Configuration, ReleaseLinks Links)
{
    public string LocalKit { get; init; } = "";
    public KitPublicationInfo? Publication { get; init; }

    public BuildRelease Normalize()
    {
        if (Id == Guid.Empty) throw new ArgumentException("A release must have a valid ID.");
        var name = (Configuration ?? "").Trim();
        if (name.Length == 0 || name.Any(char.IsControl))
            throw new ArgumentException("Enter a configuration name for each release.");
        ArgumentNullException.ThrowIfNull(Links);
        var local = (LocalKit ?? "").Trim();
        if (local.Length != 0 && !ReleaseLinks.TryKitPath(local, out _))
            throw new ArgumentException("Local kit must be an absolute Windows or UNC file path.");
        var publication = Publication;
        if (publication is not null)
        {
            if (local.Length == 0 || string.IsNullOrWhiteSpace(publication.Profile) ||
                string.IsNullOrWhiteSpace(publication.Version) ||
                publication.Profile.Any(char.IsControl) || publication.Version.Any(char.IsControl))
                throw new ArgumentException("Invalid local kit publication metadata.");
        }
        return this with { Configuration = name, Links = Links.Normalize(), LocalKit = local };
    }
}
