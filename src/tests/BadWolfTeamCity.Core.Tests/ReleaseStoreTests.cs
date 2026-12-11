using BadWolfTeamCity.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace BadWolfTeamCity.Core.Tests;

public sealed class ReleaseStoreTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private const string Server = "https://example.test/ci";
    private string Database => Path.Combine(_directory.FullName, "releases.sqlite3");
    private ReleaseStore Store => new(Database);

    private static BuildRelease Release(string configuration, ReleaseLinks? links = null) =>
        new(Guid.NewGuid(), configuration, links ?? new ReleaseLinks());

    [Fact]
    public void ReadOnlyStoreReadsReleasesAndCountsButRejectsAllSaves()
    {
        var first = Release("A", new("https://example.test/release"));
        var second = Release("B");
        Store.Save(Server, 42, [first, second]);
        var before = File.ReadAllBytes(Database);
        var reader = ReleaseStore.ForLocation(Database, Database, readOnly: true);
        Assert.True(reader.IsReadOnly);
        reader.Initialize();
        Assert.Equal(new[] { first, second }, reader.Load(Server, 42).ToArray());
        Assert.Equal(2, reader.GetReleaseCounts(Server)[42]);
        Assert.Throws<InvalidOperationException>(() => reader.Save(Server, 42, [first]));
        Assert.Throws<InvalidOperationException>(() => reader.Save(Server, 42, []));
        Assert.Throws<InvalidOperationException>(() => reader.Save(Server, 43, [second]));
        Assert.Equal(before, File.ReadAllBytes(Database));
        Assert.Single(_directory.GetFiles());
    }

    [Fact]
    public void ReadOnlyStoreSeesChangesCommittedByAnotherConnection()
    {
        Store.Initialize();
        var reader = ReleaseStore.ForLocation(Database, Database, readOnly: true);
        Assert.Empty(reader.Load(Server, 42));
        var release = Release("New");
        Store.Save(Server, 42, [release]);
        Assert.Equal(release, Assert.Single(reader.Load(Server, 42)));
        Assert.Equal(1, reader.GetReleaseCounts(Server)[42]);
    }

    [Fact]
    public void ReadOnlyModeNeverCreatesEvenTheDefaultDatabase()
    {
        var reader = ReleaseStore.ForLocation(Database, null, readOnly: true);
        Assert.Throws<SqliteException>(() => reader.Initialize());
        Assert.Throws<InvalidOperationException>(() => reader.Save(Server, 42, [Release("A")]));
        Assert.False(File.Exists(Database));
    }

    [Fact]
    public void ReadOnlyModeDoesNotMigrateLegacyDatabase()
    {
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE release_links (
                    server_url TEXT NOT NULL, build_id INTEGER NOT NULL,
                    jira_release TEXT NOT NULL, confluence_release_notes TEXT NOT NULL,
                    kit TEXT NOT NULL, updated_utc TEXT NOT NULL,
                    PRIMARY KEY (server_url, build_id)
                );
                INSERT INTO release_links VALUES
                    ('https://example.test/ci/', 42, 'https://example.test/jira', '', '', '2026-01-01');
                """;
            command.ExecuteNonQuery();
        }
        var before = File.ReadAllBytes(Database);
        var reader = ReleaseStore.ForLocation(Database, Database, readOnly: true);
        var error = Assert.Throws<InvalidOperationException>(() => reader.Initialize());
        Assert.Contains("migrated by an editor", error.Message);
        Assert.Equal(before, File.ReadAllBytes(Database));
        Store.Initialize();
        Assert.Equal("Default", Assert.Single(reader.Load(Server, 42)).Configuration);
    }

    [Fact]
    public void DefaultDatabaseIsCreatedButConfiguredLocationMustExist()
    {
        var missing = Path.Combine(_directory.FullName, "missing", "shared.sqlite3");
        Assert.Throws<SqliteException>(() => ReleaseStore.ForLocation(Database, missing).Initialize());
        Assert.False(File.Exists(missing));
        Assert.False(Directory.Exists(Path.GetDirectoryName(missing)!));
        Assert.False(File.Exists(Database));

        ReleaseStore.ForLocation(Database, null).Initialize();
        Assert.True(File.Exists(Database));
    }

    [Fact]
    public void ConfiguredDatabaseCanBeSharedAndNeverFallsBackToDefault()
    {
        var shared = Path.Combine(_directory.FullName, "shared.sqlite3");
        var first = Release("Shared");
        new ReleaseStore(shared).Save(Server, 42, [first]);

        var colleague = ReleaseStore.ForLocation(Database, shared);
        colleague.Initialize();
        Assert.Equal(first, Assert.Single(colleague.Load(Server, 42)));
        var second = Release("From colleague");
        colleague.Save(Server, 42, [first, second]);
        Assert.Equal(new[] { first, second }, new ReleaseStore(shared).Load(Server, 42).ToArray());
        Assert.False(File.Exists(Database));

        File.Delete(shared);
        Assert.Throws<SqliteException>(() => colleague.GetReleaseCounts(Server));
        Assert.False(File.Exists(shared));
        Assert.False(File.Exists(Database));
    }

    [Fact]
    public void ConfiguredDatabaseDoesNotModifyUnrelatedSqliteFile()
    {
        var other = Path.Combine(_directory.FullName, "other.sqlite3");
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = other, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE unrelated (id INTEGER);";
            command.ExecuteNonQuery();
        }

        Assert.Throws<InvalidDataException>(() => ReleaseStore.ForLocation(Database, other).Initialize());
        using var check = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = other, Pooling = false }.ToString());
        check.Open();
        using var query = check.CreateCommand();
        query.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
        Assert.Equal("unrelated", query.ExecuteScalar());
        query.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name = 'build_releases';";
        Assert.Equal(0L, query.ExecuteScalar());
    }

    [Fact]
    public void ConfiguredDatabaseRejectsWalMode()
    {
        Store.Initialize();
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL;";
            Assert.Equal("wal", command.ExecuteScalar());
        }

        var error = Assert.Throws<InvalidOperationException>(() =>
            ReleaseStore.ForLocation(Database, Database).Initialize());
        Assert.Contains("DELETE journal mode", error.Message);
    }

    [Fact]
    public void RelativeOrBlankConfiguredPathIsRejected()
    {
        Assert.Throws<ArgumentException>(() => ReleaseStore.ForLocation(Database, "shared.sqlite3"));
        Assert.Throws<ArgumentException>(() => ReleaseStore.ForLocation(Database, " "));
    }

    [Fact]
    public async Task SeparateConnectionsCanSaveDifferentBuildsWithoutLosingData()
    {
        Store.Initialize();
        var first = Release("A");
        var second = Release("B");
        await Task.WhenAll(
            Task.Run(() => ReleaseStore.ForLocation(Database, Database).Save(Server, 42, [first], [])),
            Task.Run(() => ReleaseStore.ForLocation(Database, Database).Save(Server, 43, [second], [])));
        Assert.Equal(first, Assert.Single(Store.Load(Server, 42)));
        Assert.Equal(second, Assert.Single(Store.Load(Server, 43)));
    }

    [Fact]
    public void ReleaseCountsAreGroupedByBuildAndScopedToServer()
    {
        Store.Save(Server, 42, [Release("A"), Release("B")]);
        Store.Save(Server, 43, [Release("C")]);
        Store.Save("https://other.example.test/ci", 42, [Release("D")]);
        var counts = Store.GetReleaseCounts("https://EXAMPLE.test:443/ci/");
        Assert.Equal(2, counts.Count);
        Assert.Equal(2, counts[42]);
        Assert.Equal(1, counts[43]);
        Assert.False(counts.ContainsKey(44));
        Assert.Equal(1, Assert.Single(Store.GetReleaseCounts("https://other.example.test/ci")).Value);
        Assert.Empty(Store.GetReleaseCounts("https://example.test/other"));
    }

    [Fact]
    public void ReleaseCountsReflectAddsAndDeletesIncludingNamedReleasesWithoutLinks()
    {
        Assert.Empty(Store.GetReleaseCounts(Server));
        var first = Release("A");
        var second = Release("B");
        Store.Save(Server, 42, [first, second]);
        Assert.Equal(2, Store.GetReleaseCounts(Server)[42]);
        Store.Save(Server, 42, [second]);
        Assert.Equal(1, Store.GetReleaseCounts(Server)[42]);
        Store.Save(Server, 42, []);
        Assert.Empty(Store.GetReleaseCounts(Server));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(3, true)]
    public void BuildReleaseMarkerReflectsSavedReleaseCount(int? count, bool expected)
    {
        var build = new TeamCityBuild(42, "App", "Application", "12#1.2.3", "", "", "", null, null, null, "")
            { ReleaseCount = count };
        Assert.Equal(expected, build.HasReleases);
    }

    [Fact]
    public void MissingBuildHasNoReleases()
    {
        Assert.Empty(Store.Load(Server, 42));
        Assert.True(File.Exists(Database));
    }

    [Fact]
    public void MultipleReleasesOfOneBuildPersistWithIndependentLinksAndStableOrder()
    {
        var first = Release("Configuration A", new("https://jira.example.test/releases/42",
            "https://wiki.example.test/pages/viewpage.action?pageId=123", @"\\files.example.test\releases\kit A.zip"));
        var second = Release("Configuration B", new("https://jira.example.test/releases/43",
            "https://wiki.example.test/pages/viewpage.action?pageId=456", @"C:\Kits\kit B.zip"));
        Store.Save(Server, 42, [first, second]);
        Assert.Equal(new[] { first, second }, Store.Load("https://EXAMPLE.test:443/ci/", 42).ToArray());
    }

    [Fact]
    public void DifferentBuildsAndServersHaveIndependentReleases()
    {
        var first = Release("A", new("https://example.test/release/1"));
        var second = Release("B", new("https://example.test/release/2"));
        var third = Release("C", new("https://example.test/release/3"));
        Store.Save(Server, 42, [first]);
        Store.Save(Server, 43, [second]);
        Store.Save("https://other.example.test/ci", 42, [third]);
        Assert.Equal(first, Assert.Single(Store.Load(Server, 42)));
        Assert.Equal(second, Assert.Single(Store.Load(Server, 43)));
        Assert.Equal(third, Assert.Single(Store.Load("https://other.example.test/ci", 42)));
        Assert.Empty(Store.Load("https://example.test/other", 42));
    }

    [Fact]
    public void RenameAndEditPreserveIdAndOtherReleases()
    {
        var first = Release("A", new("https://example.test/jira", "https://example.test/notes", @"C:\Kits"));
        var second = Release("B");
        Store.Save(Server, 42, [first, second]);
        var updated = first with { Configuration = "A renamed", Links = new("", "https://example.test/notes2", "https://example.test/kit.zip") };
        Store.Save(Server, 42, [updated, second], [first, second]);
        Assert.Equal(new[] { updated, second }, Store.Load(Server, 42).ToArray());
    }

    [Fact]
    public void ReleaseWithNoLinksIsRetained()
    {
        var release = Release("A", new("https://example.test/jira"));
        Store.Save(Server, 42, [release]);
        var cleared = release with { Links = new("  ", "", " ") };
        Store.Save(Server, 42, [cleared]);
        Assert.Equal(release with { Links = new ReleaseLinks() }, Assert.Single(Store.Load(Server, 42)));
    }

    [Fact]
    public void DeleteOnlyRemovesExplicitlyRemovedReleasesFromSelectedBuild()
    {
        var first = Release("A");
        var second = Release("B");
        var other = Release("Other");
        Store.Save(Server, 42, [first, second]);
        Store.Save(Server, 43, [other]);
        Store.Save(Server, 42, [second]);
        Assert.Equal(second, Assert.Single(Store.Load(Server, 42)));
        Store.Save(Server, 42, []);
        Assert.Empty(Store.Load(Server, 42));
        Assert.Equal(other, Assert.Single(Store.Load(Server, 43)));
    }

    [Fact]
    public void InvalidUpdateDoesNotReplaceAnyExistingReleases()
    {
        var old = Release("A", new("https://example.test/jira"));
        var other = Release("B");
        Store.Save(Server, 42, [old, other]);
        Assert.Throws<ArgumentException>(() => Store.Save(Server, 42,
            [old with { Configuration = "changed" }, other with { Links = new("javascript:alert(1)") }]));
        Assert.Equal(new[] { old, other }, Store.Load(Server, 42).ToArray());
    }

    [Fact]
    public void DuplicateIdsAreRejectedButConfigurationNamesAreNotKeys()
    {
        var first = Release("Same");
        var second = Release("Same");
        Store.Save(Server, 42, [first, second]);
        Assert.Throws<ArgumentException>(() => Store.Save(Server, 42, [first, first]));
        Assert.Equal(new[] { first, second }, Store.Load(Server, 42).ToArray());
    }

    [Fact]
    public void ConfigurationNameIsRequired()
    {
        Assert.Throws<ArgumentException>(() => Store.Save(Server, 42, [Release(" ")]));
        Assert.Throws<ArgumentException>(() => Store.Save(Server, 42, [Release("A\nB")]));
        Assert.Throws<ArgumentException>(() => Store.Save(Server, 42, [new BuildRelease(Guid.Empty, "A", new())]));
        Assert.Empty(Store.Load(Server, 42));
    }

    [Fact]
    public void StaleEditorCannotOverwriteNewlySavedReleases()
    {
        var original = Store.Load(Server, 42);
        var other = Release("Other editor");
        Store.Save(Server, 42, [other], original);
        Assert.Throws<InvalidOperationException>(() => Store.Save(Server, 42, [Release("Stale editor")], original));
        Assert.Equal(other, Assert.Single(Store.Load(Server, 42)));
    }

    [Fact]
    public void ParameterizedStoragePreservesQuotesAndTrimsWhitespace()
    {
        var release = Release(" Configuration 'A' ", new(" https://example.test/jira?title=it's%20ready ",
            "https://example.test/notes?version=1.2.3&state=done", @"C:\Kits\it's ready.zip"));
        Store.Save(Server, 42, [release]);
        Assert.Equal(release.Normalize(), Assert.Single(Store.Load(Server, 42)));
    }

    [Fact]
    public void MigratesLegacySingleReleaseRowsExactlyOnce()
    {
        using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE release_links (
                    server_url TEXT NOT NULL, build_id INTEGER NOT NULL CHECK(build_id > 0),
                    jira_release TEXT NOT NULL, confluence_release_notes TEXT NOT NULL, kit TEXT NOT NULL,
                    updated_utc TEXT NOT NULL, PRIMARY KEY (server_url, build_id)
                );
                INSERT INTO release_links VALUES
                    ('https://example.test/ci/', 42, 'https://example.test/jira',
                     'https://example.test/notes', 'C:\Kits\A', '2026-01-01T00:00:00Z'),
                    ('https://example.test/ci/', 43, 'https://example.test/other',
                     '', '', '2026-01-01T00:00:00Z');
                """;
            command.ExecuteNonQuery();
        }
        var counts = Store.GetReleaseCounts(Server);
        Assert.Equal(2, counts.Count);
        Assert.Equal(1, counts[42]);
        Assert.Equal(1, counts[43]);
        var migrated = Assert.Single(Store.Load(Server, 42));
        Assert.Equal("Default", migrated.Configuration);
        Assert.NotEqual(Guid.Empty, migrated.Id);
        Assert.Equal(new ReleaseLinks("https://example.test/jira", "https://example.test/notes", @"C:\Kits\A"), migrated.Links);
        Assert.Equal(migrated, Assert.Single(Store.Load(Server, 42)));
        var other = Assert.Single(Store.Load(Server, 43));
        Assert.Equal("https://example.test/other", other.Links.JiraRelease);
        var additional = Release("B");
        Store.Save(Server, 42, [migrated, additional]);
        Assert.Equal(new[] { migrated, additional }, Store.Load(Server, 42).ToArray());
        Store.Save(Server, 42, []);
        Assert.Empty(Store.Load(Server, 42));
        Assert.Equal(other, Assert.Single(Store.Load(Server, 43)));
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("file:///C:/Kits")]
    [InlineData("https://user:pass@example.test/release")]
    [InlineData("not a URL")]
    [InlineData("https://example.test/release\nhttps://other.example.test")]
    public void RejectsInvalidJiraAndConfluenceLinks(string value)
    {
        Assert.Throws<ArgumentException>(() => new ReleaseLinks(value).Normalize());
        Assert.Throws<ArgumentException>(() => new ReleaseLinks(ConfluenceReleaseNotes: value).Normalize());
    }

    [Theory]
    [InlineData("https://example.test/kit.zip")]
    [InlineData("http://example.test/kit")]
    [InlineData(@"C:\Kits\release 42")]
    [InlineData(@"\\files.example.test\share\release 42.zip")]
    [InlineData(@"\\files.example.test\share")]
    [InlineData("file:///C:/Kits/release%2042")]
    [InlineData("file://files.example.test/share/release%2042.zip")]
    public void AcceptsWebAndWindowsKitLinks(string value) =>
        Assert.Equal(value, new ReleaseLinks(Kit: value).Normalize().Kit);

    [Theory]
    [InlineData("relative/kit")]
    [InlineData("C:relative")]
    [InlineData("javascript:alert(1)")]
    [InlineData(@"\\.\pipe\device")]
    [InlineData(@"\\?\C:\device")]
    [InlineData("file:///C:/Kits?query=value")]
    public void RejectsUnsafeOrRelativeKitPaths(string value) =>
        Assert.Throws<ArgumentException>(() => new ReleaseLinks(Kit: value).Normalize());

    [Fact]
    public void FileUrlsResolveToWindowsPaths()
    {
        Assert.True(ReleaseLinks.TryKitPath("file:///C:/Kits/release%2042.zip", out var local));
        Assert.Equal(@"C:\Kits\release 42.zip", local);
        Assert.True(ReleaseLinks.TryKitPath("file://files.example.test/share/release%2042.zip", out var network));
        Assert.Equal(@"\\files.example.test\share\release 42.zip", network);
    }

    [Fact]
    public void RejectsInvalidBuildId()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Store.Save(Server, 0, []));
        Assert.Throws<ArgumentOutOfRangeException>(() => Store.Load(Server, -1));
    }

    [Fact]
    public void LocalKitAndPublishedFolderPersistSeparatelyAndViewersNeverLoadLocalMetadata()
    {
        var release = Release("Example", new ReleaseLinks(Kit: @"\\server\share\published")) with
        {
            LocalKit = @"C:\Local\kit.zip",
            Publication = new BadWolfTeamCity.Kit.Abstractions.KitPublicationInfo("profile", "1.2.3.5")
        };
        Store.Save(Server, 42, [release]);
        var reopened = new ReleaseStore(Database);
        Assert.Equal(release, Assert.Single(reopened.Load(Server, 42)));
        var before = File.ReadAllBytes(Database);
        var viewer = new ReleaseStore(Database, readOnly: true);
        Assert.Equal(release with { LocalKit = "", Publication = null }, Assert.Single(viewer.Load(Server, 42)));
        Assert.Equal(before, File.ReadAllBytes(Database));
        var updated = release with { LocalKit = @"C:\Local\other.zip", Publication = null };
        reopened.Save(Server, 42, [updated], [release]);
        Assert.Equal(updated, Assert.Single(Store.Load(Server, 42)));
        Assert.Throws<InvalidOperationException>(() => Store.Save(Server, 42, [release], [release]));
    }

    [Fact]
    public void ExistingDatabaseWithoutLocalKitColumnsCanBeReadBeforeEditorMigratesIt()
    {
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE build_releases (
                    server_url TEXT NOT NULL, build_id INTEGER NOT NULL,
                    release_id TEXT NOT NULL, configuration TEXT NOT NULL,
                    jira_release TEXT NOT NULL, confluence_release_notes TEXT NOT NULL,
                    kit TEXT NOT NULL, sort_order INTEGER NOT NULL, updated_utc TEXT NOT NULL,
                    PRIMARY KEY (server_url, build_id, release_id)
                );
                INSERT INTO build_releases VALUES ('https://example.test/', 42, '11111111111111111111111111111111',
                    'Existing', '', '', 'https://example.test/kit', 0, '');
                """;
            command.ExecuteNonQuery();
        }
        // Use the fixture's server normalization independently of its Server constant.
        const string server = "https://example.test/";
        var before = File.ReadAllBytes(Database);
        var viewer = new ReleaseStore(Database, readOnly: true);
        var old = Assert.Single(viewer.Load(server, 42));
        Assert.Empty(old.LocalKit);
        Assert.Equal(before, File.ReadAllBytes(Database));
        var editor = new ReleaseStore(Database);
        Assert.Equal(old, Assert.Single(editor.Load(server, 42)));
        var changed = old with { LocalKit = @"C:\Local\kit.zip" };
        editor.Save(server, 42, [changed], [old]);
        Assert.Equal(changed, Assert.Single(editor.Load(server, 42)));
        Assert.Equal(old, Assert.Single(viewer.Load(server, 42)));
    }

    [Fact]
    public void LocalKitRejectsWebUrlsAndOrphanedPublicationMetadata()
    {
        Assert.Throws<ArgumentException>(() => (Release("Example") with { LocalKit = "https://example.test/kit.zip" }).Normalize());
        Assert.Throws<ArgumentException>(() => (Release("Example") with
        {
            Publication = new BadWolfTeamCity.Kit.Abstractions.KitPublicationInfo("profile", "1.2.3.4")
        }).Normalize());
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
