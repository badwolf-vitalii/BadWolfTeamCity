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
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS build_releases (
                    server_url TEXT NOT NULL,
                    build_id INTEGER NOT NULL CHECK(build_id > 0),
                    release_id TEXT NOT NULL,
                    configuration TEXT NOT NULL CHECK(length(trim(configuration)) > 0),
                    jira_release TEXT NOT NULL,
                    confluence_release_notes TEXT NOT NULL,
                    kit TEXT NOT NULL,
                    sort_order INTEGER NOT NULL,
                    updated_utc TEXT NOT NULL,
                    PRIMARY KEY (server_url, build_id, release_id)
                );
                """;
            command.ExecuteNonQuery();

            // The first release feature stored just one set of links per build.
            // Copy all old rows and remove the old table in a single transaction.
            command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'release_links';";
            if (Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
            {
                command.CommandText = """
                    INSERT INTO build_releases
                        (server_url, build_id, release_id, configuration, jira_release,
                         confluence_release_notes, kit, sort_order, updated_utc)
                    SELECT server_url, build_id, lower(hex(randomblob(16))), 'Default',
                           jira_release, confluence_release_notes, kit, 0, updated_utc
                    FROM release_links;
                    DROP TABLE release_links;
                    """;
                command.ExecuteNonQuery();
            }
            transaction.Commit();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static string NormalizeKey(string server, long buildId)
    {
        if (buildId <= 0) throw new ArgumentOutOfRangeException(nameof(buildId));
        return TeamCityClient.NormalizeServer(server).AbsoluteUri;
    }

    private static void BindKey(SqliteCommand command, string normalizedServer, long buildId)
    {
        command.Parameters.AddWithValue("$server", normalizedServer);
        command.Parameters.AddWithValue("$id", buildId);
    }

    private static IReadOnlyList<BuildRelease> Read(SqliteConnection connection, SqliteTransaction? transaction,
        string normalizedServer, long buildId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        BindKey(command, normalizedServer, buildId);
        command.CommandText = """
            SELECT release_id, configuration, jira_release, confluence_release_notes, kit
            FROM build_releases WHERE server_url = $server AND build_id = $id
            ORDER BY sort_order, release_id;
            """;
        using var reader = command.ExecuteReader();
        var result = new List<BuildRelease>();
        while (reader.Read())
            result.Add(new BuildRelease(Guid.ParseExact(reader.GetString(0), "N"), reader.GetString(1),
                new ReleaseLinks(reader.GetString(2), reader.GetString(3), reader.GetString(4))));
        return result;
    }

    /// <summary>Read all release counts for one server in a single indexed query.</summary>
    public IReadOnlyDictionary<long, int> GetReleaseCounts(string server)
    {
        var normalizedServer = TeamCityClient.NormalizeServer(server).AbsoluteUri;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT build_id, COUNT(*)
            FROM build_releases
            WHERE server_url = $server
            GROUP BY build_id;
            """;
        command.Parameters.AddWithValue("$server", normalizedServer);
        using var reader = command.ExecuteReader();
        var counts = new Dictionary<long, int>();
        while (reader.Read())
            counts.Add(reader.GetInt64(0), checked((int)reader.GetInt64(1)));
        return counts;
    }

    public IReadOnlyList<BuildRelease> Load(string server, long buildId)
    {
        var normalizedServer = NormalizeKey(server, buildId);
        using var connection = Open();
        return Read(connection, null, normalizedServer, buildId);
    }

    /// <summary>
    /// Atomically save the ordered releases of a single build. When supplied,
    /// the original snapshot prevents concurrent editors from overwriting one another.
    /// </summary>
    public void Save(string server, long buildId, IReadOnlyList<BuildRelease> releases,
        IReadOnlyList<BuildRelease>? original = null)
    {
        ArgumentNullException.ThrowIfNull(releases);
        var normalizedServer = NormalizeKey(server, buildId);
        var normalized = releases.Select(r => r.Normalize()).ToArray();
        if (normalized.Select(r => r.Id).Distinct().Count() != normalized.Length)
            throw new ArgumentException("A release ID cannot occur more than once for the same build.");

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        if (original is not null && !Read(connection, transaction, normalizedServer, buildId).SequenceEqual(original))
            throw new InvalidOperationException("The saved releases have changed in another window. Reopen this dialog before editing.");

        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            BindKey(delete, normalizedServer, buildId);
            delete.CommandText = "DELETE FROM build_releases WHERE server_url = $server AND build_id = $id;";
            delete.ExecuteNonQuery();
        }

        for (var index = 0; index < normalized.Length; index++)
        {
            var release = normalized[index];
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            BindKey(insert, normalizedServer, buildId);
            insert.CommandText = """
                INSERT INTO build_releases
                    (server_url, build_id, release_id, configuration, jira_release,
                     confluence_release_notes, kit, sort_order, updated_utc)
                VALUES ($server, $id, $release, $configuration, $jira, $notes, $kit, $order, $updated);
                """;
            insert.Parameters.AddWithValue("$release", release.Id.ToString("N"));
            insert.Parameters.AddWithValue("$configuration", release.Configuration);
            insert.Parameters.AddWithValue("$jira", release.Links.JiraRelease);
            insert.Parameters.AddWithValue("$notes", release.Links.ConfluenceReleaseNotes);
            insert.Parameters.AddWithValue("$kit", release.Links.Kit);
            insert.Parameters.AddWithValue("$order", index);
            insert.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
