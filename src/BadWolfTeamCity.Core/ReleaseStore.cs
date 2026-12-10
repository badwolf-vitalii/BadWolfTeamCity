using System.Globalization;
using Microsoft.Data.Sqlite;

namespace BadWolfTeamCity.Core;

/// <summary>Local release associations, independent of TeamCity credentials.</summary>
public sealed class ReleaseStore
{
    private readonly string _databasePath;

    public ReleaseStore(string databasePath) => _databasePath = Path.GetFullPath(databasePath);

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS release_links (
                    server_url TEXT NOT NULL,
                    build_id INTEGER NOT NULL CHECK(build_id > 0),
                    jira_release TEXT NOT NULL,
                    confluence_release_notes TEXT NOT NULL,
                    kit TEXT NOT NULL,
                    updated_utc TEXT NOT NULL,
                    PRIMARY KEY (server_url, build_id)
                );
                """;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static void BindKey(SqliteCommand command, string server, long buildId)
    {
        if (buildId <= 0) throw new ArgumentOutOfRangeException(nameof(buildId));
        command.Parameters.AddWithValue("$server", TeamCityClient.NormalizeServer(server).AbsoluteUri);
        command.Parameters.AddWithValue("$id", buildId);
    }

    public ReleaseLinks Load(string server, long buildId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        BindKey(command, server, buildId);
        command.CommandText = """
            SELECT jira_release, confluence_release_notes, kit
            FROM release_links WHERE server_url = $server AND build_id = $id;
            """;
        using var reader = command.ExecuteReader();
        return reader.Read() ? new ReleaseLinks(reader.GetString(0), reader.GetString(1), reader.GetString(2)) : new();
    }

    public void Save(string server, long buildId, ReleaseLinks links)
    {
        ArgumentNullException.ThrowIfNull(links);
        var normalized = links.Normalize();
        using var connection = Open();
        using var command = connection.CreateCommand();
        BindKey(command, server, buildId);
        if (normalized.IsEmpty)
        {
            command.CommandText = "DELETE FROM release_links WHERE server_url = $server AND build_id = $id;";
        }
        else
        {
            command.CommandText = """
                INSERT INTO release_links (server_url, build_id, jira_release, confluence_release_notes, kit, updated_utc)
                VALUES ($server, $id, $jira, $notes, $kit, $updated)
                ON CONFLICT(server_url, build_id) DO UPDATE SET
                    jira_release = excluded.jira_release,
                    confluence_release_notes = excluded.confluence_release_notes,
                    kit = excluded.kit,
                    updated_utc = excluded.updated_utc;
                """;
            command.Parameters.AddWithValue("$jira", normalized.JiraRelease);
            command.Parameters.AddWithValue("$notes", normalized.ConfluenceReleaseNotes);
            command.Parameters.AddWithValue("$kit", normalized.Kit);
            command.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        }
        command.ExecuteNonQuery();
    }
}
