using System.Text.RegularExpressions;

namespace BadWolfTeamCity.Core;

public sealed record ReleaseLinks(string JiraRelease = "", string ConfluenceReleaseNotes = "", string Kit = "")
{
    public bool IsEmpty => JiraRelease.Length == 0 && ConfluenceReleaseNotes.Length == 0 && Kit.Length == 0;

    public ReleaseLinks Normalize() => new(
        NormalizeWeb(JiraRelease, "Jira release"),
        NormalizeWeb(ConfluenceReleaseNotes, "Confluence release notes"),
        NormalizeKit(Kit));

    private static string Clean(string? value, string label)
    {
        var trimmed = (value ?? "").Trim();
        if (trimmed.Any(char.IsControl))
            throw new ArgumentException(label + " must be a single link.");
        return trimmed;
    }

    public static bool TryWebUri(string value, out Uri? uri)
    {
        uri = null;
        if (value.Any(char.IsControl) ||
            !Uri.TryCreate(value, UriKind.Absolute, out var candidate) ||
            (candidate.Scheme != Uri.UriSchemeHttps && candidate.Scheme != Uri.UriSchemeHttp) ||
            string.IsNullOrEmpty(candidate.Host) || candidate.UserInfo.Length != 0)
            return false;
        uri = candidate;
        return true;
    }

    private static string NormalizeWeb(string? value, string label)
    {
        var trimmed = Clean(value, label);
        if (trimmed.Length != 0 && !TryWebUri(trimmed, out _))
            throw new ArgumentException(label + " must be an absolute HTTP or HTTPS URL without embedded credentials.");
        return trimmed;
    }

    // Validate Windows-style paths without depending on the OS running the core tests.
    private static readonly Regex DrivePath = new(@"\A[A-Za-z]:[\\/]", RegexOptions.CultureInvariant);
    private static readonly Regex UncPath = new(@"\A\\\\[^\\/]+\\[^\\/]+(?:\\|\z)", RegexOptions.CultureInvariant);

    public static bool TryKitPath(string value, out string? path)
    {
        path = null;
        if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl)) return false;
        var candidate = value;
        if (value.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !uri.IsFile ||
                uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) return false;
            candidate = uri.LocalPath;
            // URI paths for Windows drives/UNC are normalized explicitly, even on non-Windows test hosts.
            if (candidate.Length >= 4 && candidate[0] == '/' && DrivePath.IsMatch(candidate[1..]))
                candidate = candidate[1..];
            if (uri.IsUnc && !candidate.StartsWith(@"\\", StringComparison.Ordinal))
                candidate = @"\\" + uri.Host + Uri.UnescapeDataString(uri.AbsolutePath).Replace('/', '\\');
        }
        candidate = candidate.Replace('/', '\\');
        if (candidate.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            candidate.StartsWith(@"\\.\", StringComparison.Ordinal)) return false;
        if (!DrivePath.IsMatch(candidate) && !UncPath.IsMatch(candidate)) return false;
        // Reject Windows device paths and invalid filename characters (the drive colon is permitted).
        var tail = DrivePath.IsMatch(candidate) ? candidate[2..] : candidate;
        if (tail.Any(c => c is '<' or '>' or ':' or '"' or '|' or '?' or '*' || char.IsControl(c)))
            return false;
        path = candidate;
        return true;
    }

    private static string NormalizeKit(string? value)
    {
        var trimmed = Clean(value, "Kit");
        if (trimmed.Length != 0 && !TryWebUri(trimmed, out _) && !TryKitPath(trimmed, out _))
            throw new ArgumentException("Kit must be an absolute HTTP(S) URL, Windows drive path, UNC path or file URL.");
        return trimmed;
    }
}
