using System.Diagnostics;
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

    private Uri RestUri(string path)
    {
        var url = new Uri(Server, path);
        var rest = new Uri(Server, "app/rest/");
        if (url.Scheme != rest.Scheme || url.Host != rest.Host || url.Port != rest.Port
            || !url.AbsolutePath.StartsWith(rest.AbsolutePath, StringComparison.Ordinal)
            || url.UserInfo.Length != 0 || url.Fragment.Length != 0)
            throw new InvalidOperationException("The REST URL is outside the configured TeamCity server.");
        return url;
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new HttpRequestException("TeamCity denied access. Check the token and project permissions.",
                null, response.StatusCode);
        if ((int)response.StatusCode is >= 300 and < 400)
            throw new HttpRequestException("TeamCity redirected the API request. Check the server base URL and authentication.",
                null, response.StatusCode);
        response.EnsureSuccessStatusCode();
    }

    private async Task<XElement> GetAsync(string path, CancellationToken ct)
    {
        using var response = await _http.GetAsync(RestUri(path), ct).ConfigureAwait(false);
        EnsureSuccess(response);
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

    private const string BuildFields = "build(id,buildTypeId,buildType(name),number,branchName,status,state,queuedDate,startDate,finishDate,revisions(revision(version)))";

    public async Task<IReadOnlyList<TeamCityBuild>> GetBuildsAsync(string projectId,
        string? configurationId, int count = 100, CancellationToken ct = default)
    {
        if (count is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(count));
        var scope = configurationId is null
            ? "affectedProject:(id:" + Id(projectId) + ")"
            : "buildType:(id:" + Id(configurationId) + ")";
        var locator = scope + ",defaultFilter:false,branch:default:any,count:" +
            count.ToString(CultureInfo.InvariantCulture);
        var root = await GetAsync("app/rest/builds" + Query(locator, BuildFields), ct).ConfigureAwait(false);
        return ParseBuilds(root);
    }

    /// <summary>Fetch a build by its stable ID, regardless of branch, state or history limit.</summary>
    public async Task<TeamCityBuild> GetBuildAsync(long buildId, CancellationToken ct = default)
    {
        if (buildId <= 0) throw new ArgumentOutOfRangeException(nameof(buildId));
        var root = await GetAsync("app/rest/builds/id:" + buildId.ToString(CultureInfo.InvariantCulture) +
            "?fields=" + Uri.EscapeDataString(BuildFields[6..^1]), ct).ConfigureAwait(false);
        Require(root, "build");
        var rows = ParseBuilds(new XElement("builds", root));
        return rows.Count == 1 && rows[0].Id == buildId ? rows[0] :
            throw new InvalidDataException("TeamCity did not return the requested build.");
    }

    /// <summary>Read a page of finished builds for an exact configuration across branches.</summary>
    public async Task<IReadOnlyList<TeamCityBuild>> GetFinishedBuildPageAsync(string configurationId,
        int start, int count, CancellationToken ct = default)
    {
        if (start < 0) throw new ArgumentOutOfRangeException(nameof(start));
        if (count is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(count));
        var locator = "buildType:(id:" + Id(configurationId) + "),defaultFilter:false,branch:default:any,state:finished,start:" +
            start.ToString(CultureInfo.InvariantCulture) + ",count:" + count.ToString(CultureInfo.InvariantCulture);
        var root = await GetAsync("app/rest/builds" + Query(locator, BuildFields), ct).ConfigureAwait(false);
        return ParseBuilds(root);
    }

    /// <summary>Retrieve every running build and recently finished builds for the project, across branches.</summary>
    public async Task<IReadOnlyList<TeamCityBuild>> GetMonitorBuildsAsync(string projectId,
        DateTimeOffset finishedSinceUtc, CancellationToken ct = default)
    {
        var scope = "affectedProject:(id:" + Id(projectId) + "),defaultFilter:false,branch:default:any,count:200";
        var since = finishedSinceUtc.UtcDateTime.ToString("yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture) + "+0000";
        var running = await GetMonitorPagesAsync(scope + ",state:running", ct).ConfigureAwait(false);
        // Read finishes second so a build completing during the running query is
        // represented by its final state rather than a stale running state.
        var finished = await GetMonitorPagesAsync(scope + ",state:finished,finishDate:(date:" + since +
            ",condition:after)", ct).ConfigureAwait(false);
        return running.Concat(finished).GroupBy(b => b.Id)
            .Select(g => g.Last()).ToArray();
    }

    private async Task<IReadOnlyList<TeamCityBuild>> GetMonitorPagesAsync(string locator, CancellationToken ct)
    {
        string? path = "app/rest/builds" + Query(locator, "nextHref," + BuildFields);
        var pages = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<TeamCityBuild>();
        while (!string.IsNullOrEmpty(path))
        {
            if (!pages.Add(path) || pages.Count > 100)
                throw new InvalidDataException("Unexpected build monitoring pagination.");
            var root = await GetAsync(path, ct).ConfigureAwait(false);
            rows.AddRange(ParseBuilds(root));
            path = (string?)root.Attribute("nextHref");
        }
        return rows;
    }

    private static IReadOnlyList<TeamCityBuild> ParseBuilds(XElement root)
    {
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

    private static string ArtifactRoot(long buildId)
    {
        if (buildId <= 0) throw new ArgumentOutOfRangeException(nameof(buildId));
        return "app/rest/builds/id:" + buildId.ToString(CultureInfo.InvariantCulture) + "/artifacts";
    }

    private Uri ArtifactUri(long buildId, string href)
    {
        var url = RestUri(href);
        var root = new Uri(Server, ArtifactRoot(buildId));
        if (url.AbsolutePath != root.AbsolutePath &&
            !url.AbsolutePath.StartsWith(root.AbsolutePath + "/", StringComparison.Ordinal))
            throw new InvalidOperationException("The artifact URL is outside the selected build.");
        return url;
    }

    /// <summary>Check published artifact metadata without downloading any files.</summary>
    public async Task<bool> HasDownloadableArtifactsAsync(long buildId, CancellationToken ct = default)
    {
        var pending = new Queue<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        pending.Enqueue(ArtifactRoot(buildId));
        while (pending.TryDequeue(out var href))
        {
            ct.ThrowIfCancellationRequested();
            var uri = ArtifactUri(buildId, href).AbsoluteUri;
            if (!visited.Add(uri)) continue;
            if (visited.Count > 100)
                throw new InvalidDataException("Too many artifact folders to check.");

            var items = await GetArtifactsAsync(buildId, uri, ct).ConfigureAwait(false);
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                if (item.CanDownload)
                {
                    // Confirm this is a link for this build, not a foreign URI.
                    _ = ArtifactUri(buildId, item.ContentHref!);
                    return true;
                }
                if (item.CanBrowse) pending.Enqueue(item.ChildrenHref!);
            }
        }
        return false;
    }

    public async Task<IReadOnlyList<TeamCityArtifact>> GetArtifactsAsync(long buildId,
        string? childrenHref = null, CancellationToken ct = default)
    {
        var url = ArtifactUri(buildId, childrenHref ?? ArtifactRoot(buildId));
        const string fields = "file(name,fullName,size,content(href),children(href))";
        var builder = new UriBuilder(url);
        var query = builder.Query.TrimStart('?');
        // Replace an existing fields selector while preserving other parameters.
        var parts = query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => !string.Equals(Uri.UnescapeDataString(p.Split('=')[0]), "fields",
                StringComparison.OrdinalIgnoreCase));
        builder.Query = string.Join("&", parts.Append("fields=" + Uri.EscapeDataString(fields)));
        var root = await GetAsync(builder.Uri.AbsoluteUri, ct).ConfigureAwait(false);
        Require(root, "files");
        return root.Elements("file").Select(e =>
        {
            var name = (string?)e.Attribute("fullName") ?? Attr(e, "name");
            var size = long.TryParse(Attr(e, "size"), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
                ? (long?)bytes : null;
            return new TeamCityArtifact(name, size, (string?)e.Element("content")?.Attribute("href"),
                (string?)e.Element("children")?.Attribute("href"));
        }).Where(a => a.Name.Length > 0)
          .OrderBy(a => a.CanDownload).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public async Task DownloadArtifactAsync(long buildId, TeamCityArtifact artifact, string destination,
        IProgress<ArtifactDownloadProgress>? progress = null, CancellationToken ct = default)
    {
        if (!artifact.CanDownload) throw new ArgumentException("Select a downloadable artifact.", nameof(artifact));
        var url = ArtifactUri(buildId, artifact.ContentHref!);
        var fullPath = Path.GetFullPath(destination);
        var temp = Path.Combine(Path.GetDirectoryName(fullPath)!, "." + Guid.NewGuid().ToString("N") + ".part");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("*/*"));
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        EnsureSuccess(response);
        // Never save an HTML login page in place of a binary artifact. HTML
        // artifacts themselves remain valid when their name identifies them.
        var extension = Path.GetExtension(artifact.Name);
        if (string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".html", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".htm", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("TeamCity returned an HTML page instead of the artifact.");

        var total = response.Content.Headers.ContentLength ?? artifact.Size;
        long received = 0;
        var clock = Stopwatch.StartNew();
        var ownsTemp = false;
        try
        {
            await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                ownsTemp = true;
                var buffer = new byte[128 * 1024];
                progress?.Report(new(0, total));
                int read;
                while ((read = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) != 0)
                {
                    await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
                    if (clock.ElapsedMilliseconds >= 100)
                    {
                        progress?.Report(new(received, total));
                        clock.Restart();
                    }
                }
                await output.FlushAsync(ct).ConfigureAwait(false);
            }
            if (total.HasValue && received != total.Value)
                throw new EndOfStreamException("The artifact download is incomplete.");
            ct.ThrowIfCancellationRequested();
            File.Move(temp, fullPath, overwrite: true);
            ownsTemp = false;
            progress?.Report(new(received, total));
        }
        finally
        {
            if (ownsTemp)
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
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

    /// <summary>Own an independently disposable download connection to this exact authenticated server.</summary>
    public TeamCityClient CreateDownloadClient() =>
        new(Server.AbsoluteUri, _http.DefaultRequestHeaders.Authorization!.Parameter!);

    public void Dispose() => _http.Dispose();
}
