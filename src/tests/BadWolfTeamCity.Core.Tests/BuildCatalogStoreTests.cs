using BadWolfTeamCity.Core;
using Xunit;

namespace BadWolfTeamCity.Core.Tests;

public sealed class BuildCatalogStoreTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private const string Server = "https://example.test/ci/";
    private string Database => Path.Combine(_root.FullName, "releases.sqlite3");
    private ReleaseStore Editor => new(Database);
    private ReleaseStore Reader => new(Database, readOnly: true);
    private static readonly TeamCityProject Project = new("A", "A", "Parent") { DisplayName = "Parent / A" };
    private static readonly BuildConfiguration[] Configurations = [new("A1", "First"), new("A2", "Second")];

    private static TeamCityBuild Build(long id, string configuration = "A1", string status = "SUCCESS") =>
        new(id, configuration, configuration, "12#abc#1.2.3-branch.42", "main", status, "finished",
            DateTimeOffset.Parse("2026-01-01T10:00:00+00:00"), null, null, "abc");

    [Fact]
    public void ViewerReadsPublishedMetadataWithoutWriting()
    {
        var first = Build(42);
        new BuildCatalogStore(Editor).Publish(Server, Project, Configurations, [first]);
        var before = File.ReadAllBytes(Database);
        var viewer = new BuildCatalogStore(Reader);
        Assert.Equal(Server, Assert.Single(viewer.GetServers()));
        var project = Assert.Single(viewer.GetProjects("https://EXAMPLE.test:443/ci"));
        Assert.Equal(Project, project.Project);
        Assert.Equal(Configurations, project.Configurations.ToArray());
        Assert.Equal(first, Assert.Single(viewer.GetBuilds(Server, Project.Id, null, 100)));
        Assert.Throws<InvalidOperationException>(() => viewer.Publish(Server, Project, Configurations, [Build(43)]));
        Assert.Equal(before, File.ReadAllBytes(Database));
    }

    [Fact]
    public void OldReleaseDatabaseCanBeReadBeforeCatalogIsPublished()
    {
        Editor.Initialize();
        var before = File.ReadAllBytes(Database);
        var viewer = new BuildCatalogStore(Reader);
        Assert.Empty(viewer.GetServers());
        Assert.Empty(viewer.GetProjects(Server));
        Assert.Empty(viewer.GetBuilds(Server, Project.Id, null, 100));
        Assert.Equal(before, File.ReadAllBytes(Database));
    }

    [Fact]
    public void RefreshUpsertsBuildsAndRetainsOtherConfigurationsAndEarlierHistory()
    {
        var publisher = new BuildCatalogStore(Editor);
        publisher.Publish(Server, Project, Configurations, [Build(1), Build(2, "A2"), Build(3)]);
        var updated = Build(3, status: "FAILURE");
        publisher.Publish(Server, Project, Configurations, [updated, Build(4)]);
        var viewer = new BuildCatalogStore(Reader);
        Assert.Equal(new long[] { 4, 3, 2, 1 }, viewer.GetBuilds(Server, Project.Id, null, 100).Select(b => b.Id));
        Assert.Equal(updated, viewer.GetBuilds(Server, Project.Id, "A1", 2)[1]);
        Assert.Equal(2L, Assert.Single(viewer.GetBuilds(Server, Project.Id, "A2", 100)).Id);
    }

    [Fact]
    public void OlderReleasedBuildRemainsVisibleOutsideRecentHistory()
    {
        new BuildCatalogStore(Editor).Publish(Server, Project, Configurations, [Build(1), Build(2), Build(3), Build(4)]);
        Editor.Save(Server, 1, [new BuildRelease(Guid.NewGuid(), "Release", new ReleaseLinks())]);
        var viewer = new BuildCatalogStore(Reader);
        Assert.Equal(new long[] { 4, 1 }, viewer.GetBuilds(Server, Project.Id, null, 1).Select(b => b.Id));
        Editor.Save(Server, 1, []);
        Assert.Equal(4L, Assert.Single(viewer.GetBuilds(Server, Project.Id, null, 1)).Id);
    }

    [Fact]
    public void ServersAndProjectsAreIsolatedAndCountsAreNotCached()
    {
        var publisher = new BuildCatalogStore(Editor);
        publisher.Publish(Server, Project, Configurations, [Build(1) with { ReleaseCount = 99 }]);
        publisher.Publish(Server, new("B", "B", null), [], [Build(2)]);
        publisher.Publish("https://other.example.test", Project, Configurations, [Build(3)]);
        var viewer = new BuildCatalogStore(Reader);
        Assert.Equal(2, viewer.GetServers().Count);
        Assert.Equal(2, viewer.GetProjects(Server).Count);
        var build = Assert.Single(viewer.GetBuilds(Server, Project.Id, null, 100));
        Assert.Equal(1L, build.Id);
        Assert.Null(build.ReleaseCount);
        Assert.Equal(3L, Assert.Single(viewer.GetBuilds("https://other.example.test", Project.Id, null, 100)).Id);
    }

    [Fact]
    public async Task IndependentPublishersRetainAllProjects()
    {
        Editor.Initialize();
        await Task.WhenAll(
            Task.Run(() => new BuildCatalogStore(Editor).Publish(Server, Project, Configurations, [Build(1)])),
            Task.Run(() => new BuildCatalogStore(Editor).Publish(Server, new("B", "B", null), [], [Build(2)])));
        Assert.Equal(2, new BuildCatalogStore(Reader).GetProjects(Server).Count);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
