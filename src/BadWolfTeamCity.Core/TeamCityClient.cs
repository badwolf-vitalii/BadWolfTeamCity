using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace BadWolfTeamCity.Core;

public sealed class TeamCityClient : IDisposable
{
    private readonly HttpClient _http;
    public Uri Server { get; }

    public TeamCityClient(string server, string token, HttpMessageHandler? handler = null)
    {
        Server = NormalizeServer(server);
        if (string.IsNullOrWhiteSpace(token) || token.Any(char.IsWhiteSpace))
            throw new ArgumentException("Enter a valid TeamCity access token.", nameof(token));

        _http = new HttpClient(handler ?? new HttpClientHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false
        })
        {
            BaseAddress = Server,
            Timeout = TimeSpan.FromSeconds(45),
            MaxResponseContentBufferSize = 16_000_000
        };
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/xml"));
    }

    public static Uri NormalizeServer(string server)
    {
        if (!Uri.TryCreate(server.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || string.IsNullOrEmpty(uri.Host)
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new ArgumentException("Enter an HTTPS TeamCity base URL, without credentials, query or fragment.");
        return new Uri(uri.AbsoluteUri.TrimEnd('/') + "/");
    }

    private static string Query(string locator, string fields) =>
        "?locator=" + Uri.EscapeDataString(locator) + "&fields=" + Uri.EscapeDataString(fields);

    private static string Id(string value)
    {
        if (!Regex.IsMatch(value, @"\A[A-Za-z0-9_.-]+\z"))
            throw new ArgumentException("Unexpected TeamCity identifier.");
        return value;
    }

    private async Task<XElement> GetAsync(string path, CancellationToken ct)
    {
        var url = new Uri(Server, path);
        var rest = new Uri(Server, "app/rest/");
        if (url.Scheme != rest.Scheme || url.Host != rest.Host || url.Port != rest.Port
            || !url.AbsolutePath.StartsWith(rest.AbsolutePath, StringComparison.Ordinal)
            || url.UserInfo.Length != 0)
            throw new InvalidOperationException("The REST URL is outside the configured TeamCity server.");

        using var response = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new HttpRequestException("TeamCity denied access. Check the token and project permissions.",
                null, response.StatusCode);
        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException("TeamCity redirected the API request. Check the server base URL and authentication.",
                null, response.StatusCode);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 16_000_000
        });
        var document = await XDocument.LoadAsync(reader, LoadOptions.None, ct).ConfigureAwait(false);
        return document.Root ?? throw new InvalidDataException("TeamCity returned an empty XML document.");
    }

    private static string Attr(XElement e, string name) => (string?)e.Attribute(name) ?? "";
    private static void Require(XElement e, string name)
    {
        if (e.Name.LocalName != name)
            throw new InvalidDataException("Unexpected TeamCity REST response. Expected " + name + ".");
    }

    public async Task<string> GetVersionAsync(CancellationToken ct = default)
    {
        var server = await GetAsync("app/rest/server?fields=version", ct).ConfigureAwait(false);
        Require(server, "server");
        return Attr(server, "version");
    }

    public async Task<IReadOnlyList<TeamCityProject>> GetProjectsAsync(CancellationToken ct = default)
    {
        var result = new Dictionary<string, TeamCityProject>(StringComparer.Ordinal);
        string? path = "app/rest/projects?fields=nextHref,project(id,name,parentProjectId)";
        var pages = new HashSet<string>(StringComparer.Ordinal);
        while (!string.IsNullOrEmpty(path))
        {
            if (!pages.Add(path) || pages.Count > 100)
                throw new InvalidDataException("Unexpected project pagination.");
            var root = await GetAsync(path, ct).ConfigureAwait(false);
            Require(root, "projects");
            foreach (var e in root.Elements("project"))
            {
                var id = Attr(e, "id");
                if (id.Length > 0) result[id] = new(id, Attr(e, "name"), (string?)e.Attribute("parentProjectId"));
            }
            path = (string?)root.Attribute("nextHref");
        }

        string FullName(TeamCityProject p)
        {
            var names = new List<string> { p.Name };
            var seen = new HashSet<string>(StringComparer.Ordinal) { p.Id };
            while (p.ParentId is { } parent && seen.Add(parent) && result.TryGetValue(parent, out var ancestor))
            {
                if (ancestor.Id != "_Root") names.Insert(0, ancestor.Name);
                p = ancestor;
            }
            return string.Join(" / ", names);
        }

        return result.Values.Where(p => p.Id != "_Root")
            .Select(p => p with { DisplayName = FullName(p) })
            .OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task<IReadOnlyList<BuildConfiguration>> GetConfigurationsAsync(
        string projectId, CancellationToken ct = default)
    {
        var root = await GetAsync("app/rest/projects/id:" + Id(projectId) +
            "/buildTypes?fields=buildType(id,name)", ct).ConfigureAwait(false);
        Require(root, "buildTypes");
        return root.Elements("buildType").Select(e => new BuildConfiguration(Attr(e, "id"), Attr(e, "name")))
            .Where(c => c.Id.Length > 0).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task<IReadOnlyList<TeamCityBuild>> GetBuildsAsync(string projectId,
        string? configurationId, int count = 100, CancellationToken ct = default)
    {
        if (count is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(count));
        var scope = configurationId is null
            ? "affectedProject:(id:" + Id(projectId) + ")"
            : "buildType:(id:" + Id(configurationId) + ")";
        var locator = scope + ",defaultFilter:false,branch:default:any,count:" +
            count.ToString(CultureInfo.InvariantCulture);
        var fields = "build(id,buildTypeId,buildType(name),number,branchName,status,state,queuedDate,startDate,finishDate,revisions(revision(version)))";
        var root = await GetAsync("app/rest/builds" + Query(locator, fields), ct).ConfigureAwait(false);
        Require(root, "builds");
        return root.Elements("build").Select(e => new TeamCityBuild(
            long.Parse(Attr(e, "id"), CultureInfo.InvariantCulture),
            Attr(e, "buildTypeId"), (string?)e.Element("buildType")?.Attribute("name") ?? Attr(e, "buildTypeId"),
            Attr(e, "number"), Attr(e, "branchName"), Attr(e, "status"), Attr(e, "state"),
            ParseDate((string?)e.Element("queuedDate")), ParseDate((string?)e.Element("startDate")),
            ParseDate((string?)e.Element("finishDate")),
            string.Join(", ", e.Element("revisions")?.Elements("revision").Select(r => Attr(r, "version"))
                .Where(v => v.Length > 0) ?? Enumerable.Empty<string>()))).ToArray();
    }

    public static DateTimeOffset? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (Regex.IsMatch(value, @"[+-]\d{4}$"))
            value = value.Insert(value.Length - 2, ":");
        return DateTimeOffset.TryParseExact(value, "yyyyMMdd'T'HHmmsszzz", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null;
    }

    public Uri BuildPage(long id)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id));
        return new Uri(Server, "viewLog.html?buildId=" + id.ToString(CultureInfo.InvariantCulture));
    }

    public void Dispose() => _http.Dispose();
}
