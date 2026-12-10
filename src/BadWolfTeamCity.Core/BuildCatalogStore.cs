using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace BadWolfTeamCity.Core;

public sealed record CachedProject(TeamCityProject Project,
    IReadOnlyList<BuildConfiguration> Configurations, DateTimeOffset UpdatedUtc);

/// <summary>Published metadata only. Readers never contact TeamCity or create cache tables.</summary>
public sealed class BuildCatalogStore(ReleaseStore database)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { IgnoreReadOnlyProperties = true };

    private static string ServerKey(string server) => TeamCityClient.NormalizeServer(server).AbsoluteUri;

    private static bool HasCatalog(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name IN ('cached_projects', 'cached_builds');";
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) == 2;
    }

    private static T Decode<T>(string json) where T : class =>
        JsonSerializer.Deserialize<T>(json, JsonOptions) ?? throw new InvalidDataException("Invalid cached TeamCity metadata.");

    public void Publish(string server, TeamCityProject project, IReadOnlyList<BuildConfiguration> configurations,
        IReadOnlyList<TeamCityBuild> builds)
    {
        if (database.IsReadOnly) throw new InvalidOperationException("The release database is read-only.");
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(configurations);
        ArgumentNullException.ThrowIfNull(builds);
        if (string.IsNullOrWhiteSpace(project.Id) || builds.Any(b => b.Id <= 0))
            throw new ArgumentException("Invalid project or build ID.");
        var key = ServerKey(server);
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS cached_projects (
                server_url TEXT NOT NULL, project_id TEXT NOT NULL,
                project_json TEXT NOT NULL, configurations_json TEXT NOT NULL,
                updated_utc TEXT NOT NULL, PRIMARY KEY (server_url, project_id)
            );
            CREATE TABLE IF NOT EXISTS cached_builds (
                server_url TEXT NOT NULL, project_id TEXT NOT NULL, build_id INTEGER NOT NULL,
                configuration_id TEXT NOT NULL, build_json TEXT NOT NULL,
                PRIMARY KEY (server_url, project_id, build_id)
            );
            CREATE INDEX IF NOT EXISTS ix_cached_builds_configuration
                ON cached_builds(server_url, project_id, configuration_id, build_id);
            """;
        command.ExecuteNonQuery();

        command.CommandText = """
            INSERT INTO cached_projects (server_url, project_id, project_json, configurations_json, updated_utc)
            VALUES ($server, $project, $metadata, $configs, $updated)
            ON CONFLICT(server_url, project_id) DO UPDATE SET
                project_json = excluded.project_json,
                configurations_json = excluded.configurations_json,
                updated_utc = excluded.updated_utc;
            """;
        command.Parameters.AddWithValue("$server", key);
        command.Parameters.AddWithValue("$project", project.Id);
        command.Parameters.AddWithValue("$metadata", JsonSerializer.Serialize(project, JsonOptions));
        command.Parameters.AddWithValue("$configs", JsonSerializer.Serialize(configurations, JsonOptions));
        command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();

        // Upsert observed builds, retaining older builds and other configurations.
        // Release counts are always read from build_releases, never from a stale snapshot.
        command.Parameters.Clear();
        command.CommandText = """
            INSERT INTO cached_builds (server_url, project_id, build_id, configuration_id, build_json)
            VALUES ($server, $project, $id, $configuration, $metadata)
            ON CONFLICT(server_url, project_id, build_id) DO UPDATE SET
                configuration_id = excluded.configuration_id, build_json = excluded.build_json
            WHERE NOT (json_extract(cached_builds.build_json, '$.State') = 'finished'
                       AND json_extract(excluded.build_json, '$.State') <> 'finished');
            """;
        command.Parameters.AddWithValue("$server", key);
        command.Parameters.AddWithValue("$project", project.Id);
        var id = command.Parameters.Add("$id", SqliteType.Integer);
        var configuration = command.Parameters.Add("$configuration", SqliteType.Text);
        var metadata = command.Parameters.Add("$metadata", SqliteType.Text);
        foreach (var build in builds)
        {
            id.Value = build.Id;
            configuration.Value = build.ConfigurationId;
            metadata.Value = JsonSerializer.Serialize(build with { ReleaseCount = null }, JsonOptions);
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public IReadOnlyList<string> GetServers()
    {
        using var connection = database.Open();
        if (!HasCatalog(connection)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT server_url FROM cached_projects ORDER BY server_url;";
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read()) result.Add(reader.GetString(0));
        return result;
    }

    public IReadOnlyList<CachedProject> GetProjects(string server)
    {
        var key = ServerKey(server);
        using var connection = database.Open();
        if (!HasCatalog(connection)) return [];
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT project_json, configurations_json, updated_utc FROM cached_projects
            WHERE server_url = $server;
            """;
        command.Parameters.AddWithValue("$server", key);
        using var reader = command.ExecuteReader();
        var projects = new List<CachedProject>();
        while (reader.Read())
            projects.Add(new(Decode<TeamCityProject>(reader.GetString(0)),
                Decode<BuildConfiguration[]>(reader.GetString(1)),
                DateTimeOffset.Parse(reader.GetString(2), CultureInfo.InvariantCulture)));
        return projects.OrderBy(p => p.Project.DisplayName, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public IReadOnlyList<TeamCityBuild> GetBuilds(string server, string projectId, string? configurationId, int count)
    {
        if (count is < 1 or > 500) throw new ArgumentOutOfRangeException(nameof(count));
        var key = ServerKey(server);
        using var connection = database.Open();
        if (!HasCatalog(connection)) return [];
        using var command = connection.CreateCommand();
        // Keep release-bearing builds accessible beyond the ordinary history window.
        command.CommandText = """
            WITH matching AS (
                SELECT b.build_id, b.build_json FROM cached_builds b
                WHERE b.server_url = $server AND b.project_id = $project
                  AND ($configuration IS NULL OR b.configuration_id = $configuration)
            ), recent AS (
                SELECT build_id FROM matching ORDER BY build_id DESC LIMIT $count
            )
            SELECT m.build_json FROM matching m
            WHERE m.build_id IN (SELECT build_id FROM recent)
               OR EXISTS (SELECT 1 FROM build_releases r
                          WHERE r.server_url = $server AND r.build_id = m.build_id)
            ORDER BY m.build_id DESC;
            """;
        command.Parameters.AddWithValue("$server", key);
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$configuration", (object?)configurationId ?? DBNull.Value);
        command.Parameters.AddWithValue("$count", count);
        using var reader = command.ExecuteReader();
        var builds = new List<TeamCityBuild>();
        while (reader.Read()) builds.Add(Decode<TeamCityBuild>(reader.GetString(0)));
        return builds;
    }
}
