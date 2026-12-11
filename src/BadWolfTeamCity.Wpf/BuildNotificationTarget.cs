using System.Globalization;
using BadWolfTeamCity.Core;
using Microsoft.Toolkit.Uwp.Notifications;

namespace BadWolfTeamCity.Wpf;

/// <summary>Stable build identity carried by a native notification, without credentials.</summary>
internal sealed record BuildNotificationTarget(string Server, string ProjectId, long BuildId)
{
    internal static bool TryParse(string arguments, out BuildNotificationTarget? target)
    {
        target = null;
        try
        {
            var args = ToastArguments.Parse(arguments);
            if (!args.TryGetValue("action", out var action) || action != "select-build" ||
                !args.TryGetValue("server", out var server) || string.IsNullOrWhiteSpace(server) ||
                !args.TryGetValue("project", out var project) || string.IsNullOrWhiteSpace(project) ||
                !args.TryGetValue("build", out var id) ||
                !long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var buildId) || buildId <= 0)
                return false;
            target = new(TeamCityClient.NormalizeServer(server).AbsoluteUri, project, buildId);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException)
        { return false; }
    }

    internal bool MatchesServer(string server)
    {
        try
        {
            return string.Equals(TeamCityClient.NormalizeServer(server).AbsoluteUri, Server, StringComparison.Ordinal);
        }
        catch (ArgumentException) { return false; }
    }
}
