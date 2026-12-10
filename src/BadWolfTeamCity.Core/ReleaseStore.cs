using System.Globalization;
using Microsoft.Data.Sqlite;
using BadWolfTeamCity.Kit.Abstractions;

namespace BadWolfTeamCity.Core;

/// <summary>File-backed release associations, independent of TeamCity credentials.</summary>
public sealed class ReleaseStore
{
    private readonly string _databasePath;
    private readonly bool _createIfMissing;

    public string DatabasePath => _databasePath;
    public bool IsReadOnly { get; }

    public ReleaseStore(string databasePath, bool createIfMissing = true, bool readOnly = false)
    {
        _databasePath = Path.GetFullPath(databasePath);
        IsReadOnly = readOnly;
        _createIfMissing = createIfMissing && !readOnly;
    }

    /// <summary>A custom database must already exist; only the default may be created automatically.</summary>
    public static ReleaseStore ForLocation(string defaultPath, string? configuredPath, bool readOnly = false)
    {
        if (configuredPath is null) return new ReleaseStore(defaultPath, readOnly: readOnly);
        var path = configuredPath.Trim();
        if (!Path.IsPathFullyQualified(path) || string.IsNullOrEmpty(Path.GetFileName(path)))
            throw new ArgumentException("Enter an absolute path to the release database file.");
        return new ReleaseStore(path, createIfMissing: false, readOnly: readOnly);
    }

    public void Initialize()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT server_url, build_id, release_id, configuration, jira_release,
                   confluence_release_notes, kit, sort_order, updated_utc
            FROM build_releases LIMIT 0;
            """;
        using var reader = command.ExecuteReader();
    }

    private static (bool Current, bool Legacy) GetSchema(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name IN ('build_releases', 'release_links');";
        using var reader = command.ExecuteReader();
        var current = false;
        var legacy = false;
        while (reader.Read())
        {
            current |= reader.GetString(0) == "build_releases";
            legacy |= reader.GetString(0) == "release_links";
        }
        return (current, legacy);
    }

    private static HashSet<string> ReleaseColumns(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA table_info(build_releases);";
        using var reader = command.ExecuteReader();
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read()) columns.Add(reader.GetString(1));
        return columns;
    }

    private static readonly string[] LocalKitColumns = ["local_kit", "publication_profile", "publication_version"];

    private static bool HasLocalKitColumns(SqliteConnection connection, SqliteTransaction? transaction = null)
    {
        var columns = ReleaseColumns(connection, transaction);
        return LocalKitColumns.All(columns.Contains);
    }

    internal SqliteConnection Open()
    {
        if (_createIfMissing) Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = _databasePath,
            Mode = IsReadOnly ? SqliteOpenMode.ReadOnly :
                _createIfMissing ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            using (var pragma = connection.CreateCommand())
            {
                // WAL requires shared memory on one host. Never use it for this
                // database, which may be opened by clients on different computers.
                pragma.CommandText = "PRAGMA journal_mode;";
                if (!string.Equals(pragma.ExecuteScalar() as string, "delete", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The release database must use DELETE journal mode. Convert it offline before sharing.");
                pragma.CommandText = IsReadOnly ? "PRAGMA query_only=ON;" : "PRAGMA synchronous=FULL;";
                pragma.ExecuteNonQuery();
            }

            var schema = GetSchema(connection);
            if (schema.Current && !schema.Legacy && (IsReadOnly || HasLocalKitColumns(connection))) return connection;
            if (IsReadOnly && schema.Legacy)
                throw new InvalidOperationException("The release database must be migrated by an editor before opening it read-only.");
            if (!_createIfMissing && !schema.Current && !schema.Legacy)
                throw new InvalidDataException("This file is not a BadWolfTeamCity release database.");

            // Normal reads do not acquire a write transaction. Schema creation or
            // migration is serialized, with a second check under the write lock.
            using var transaction = connection.BeginTransaction();
            schema = GetSchema(connection, transaction);
            if (schema.Current && !schema.Legacy && HasLocalKitColumns(connection, transaction))
            {
                transaction.Commit();
                return connection;
            }
            if (!_createIfMissing && !schema.Current && !schema.Legacy)
                throw new InvalidDataException("This file is not a BadWolfTeamCity release database.");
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
                    local_kit TEXT NOT NULL DEFAULT '',
                    publication_profile TEXT NOT NULL DEFAULT '',
                    publication_version TEXT NOT NULL DEFAULT '',
                    sort_order INTEGER NOT NULL,
                    updated_utc TEXT NOT NULL,
                    PRIMARY KEY (server_url, build_id, release_id)
                );
                """;
            command.ExecuteNonQuery();

            // Additive migration of existing databases. Older read-only clients
            // can still open them; new read-only clients never read local paths.
            var columns = ReleaseColumns(connection, transaction);
            foreach (var column in LocalKitColumns.Where(c => !columns.Contains(c)))
            {
                command.CommandText = "ALTER TABLE build_releases ADD COLUMN " + column + " TEXT NOT NULL DEFAULT '';";
                command.ExecuteNonQuery();
            }

            // The first release feature stored just one set of links per build.
            // Copy all old rows and remove the old table in a single transaction.
            if (schema.Legacy)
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
        string normalizedServer, long buildId, bool includeLocalKit)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        BindKey(command, normalizedServer, buildId);
        // A viewer can also open a database from before the local-kit migration.
        var localColumns = includeLocalKit ? ", local_kit, publication_profile, publication_version" : ", '', '', ''";
        command.CommandText = "SELECT release_id, configuration, jira_release, confluence_release_notes, kit" +
            localColumns + " FROM build_releases WHERE server_url = $server AND build_id = $id ORDER BY sort_order, release_id;";
        using var reader = command.ExecuteReader();
        var result = new List<BuildRelease>();
        while (reader.Read())
        {
            var profile = reader.GetString(6);
            var version = reader.GetString(7);
            result.Add(new BuildRelease(Guid.ParseExact(reader.GetString(0), "N"), reader.GetString(1),
                new ReleaseLinks(reader.GetString(2), reader.GetString(3), reader.GetString(4)))
            {
                LocalKit = reader.GetString(5),
                Publication = profile.Length == 0 && version.Length == 0 ? null : new KitPublicationInfo(profile, version)
            });
        }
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
        return Read(connection, null, normalizedServer, buildId, includeLocalKit: !IsReadOnly);
    }

    /// <summary>
    /// Atomically save the ordered releases of a single build. When supplied,
    /// the original snapshot prevents concurrent editors from overwriting one another.
    /// </summary>
    public void Save(string server, long buildId, IReadOnlyList<BuildRelease> releases,
        IReadOnlyList<BuildRelease>? original = null)
    {
        if (IsReadOnly) throw new InvalidOperationException("The release database is read-only.");
        ArgumentNullException.ThrowIfNull(releases);
        var normalizedServer = NormalizeKey(server, buildId);
        var normalized = releases.Select(r => r.Normalize()).ToArray();
        if (normalized.Select(r => r.Id).Distinct().Count() != normalized.Length)
            throw new ArgumentException("A release ID cannot occur more than once for the same build.");

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        if (original is not null && !Read(connection, transaction, normalizedServer, buildId, includeLocalKit: true).SequenceEqual(original))
            throw new InvalidOperationException("The saved releases have changed in another window or on another computer. Reopen this dialog before editing.");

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
                     confluence_release_notes, kit, local_kit, publication_profile, publication_version, sort_order, updated_utc)
                VALUES ($server, $id, $release, $configuration, $jira, $notes, $kit, $local, $profile, $version, $order, $updated);
                """;
            insert.Parameters.AddWithValue("$release", release.Id.ToString("N"));
            insert.Parameters.AddWithValue("$configuration", release.Configuration);
            insert.Parameters.AddWithValue("$jira", release.Links.JiraRelease);
            insert.Parameters.AddWithValue("$notes", release.Links.ConfluenceReleaseNotes);
            insert.Parameters.AddWithValue("$kit", release.Links.Kit);
            insert.Parameters.AddWithValue("$local", release.LocalKit);
            insert.Parameters.AddWithValue("$profile", release.Publication?.Profile ?? "");
            insert.Parameters.AddWithValue("$version", release.Publication?.Version ?? "");
            insert.Parameters.AddWithValue("$order", index);
            insert.Parameters.AddWithValue("$updated", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }
}
