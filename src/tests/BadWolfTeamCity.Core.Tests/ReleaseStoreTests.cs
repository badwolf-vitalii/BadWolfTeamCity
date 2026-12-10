using BadWolfTeamCity.Core;
using Xunit;

namespace BadWolfTeamCity.Core.Tests;

public sealed class ReleaseStoreTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();
    private const string Server = "https://example.test/ci";
    private string Database => Path.Combine(_directory.FullName, "releases.sqlite3");
    private ReleaseStore Store => new(Database);

    [Fact]
    public void MissingBuildHasEmptyLinks()
    {
        Assert.Equal(new ReleaseLinks(), Store.Load(Server, 42));
        Assert.True(File.Exists(Database));
    }

    [Fact]
    public void LinksPersistAcrossStoreInstancesAndNormalizeServerAddress()
    {
        var links = new ReleaseLinks("https://jira.example.test/releases/42",
            "https://wiki.example.test/pages/viewpage.action?pageId=123",
            @"\\files.example.test\releases\kit 42.zip");
        Store.Save(Server, 42, links);
        Assert.Equal(links, Store.Load("https://EXAMPLE.test:443/ci/", 42));
    }

    [Fact]
    public void DifferentBuildsAndServersHaveIndependentLinks()
    {
        var first = new ReleaseLinks("https://example.test/release/1");
        var second = new ReleaseLinks("https://example.test/release/2");
        var third = new ReleaseLinks("https://example.test/release/3");
        Store.Save(Server, 42, first);
        Store.Save(Server, 43, second);
        Store.Save("https://other.example.test/ci", 42, third);
        Assert.Equal(first, Store.Load(Server, 42));
        Assert.Equal(second, Store.Load(Server, 43));
        Assert.Equal(third, Store.Load("https://other.example.test/ci", 42));
        Assert.True(Store.Load("https://example.test/other", 42).IsEmpty);
    }

    [Fact]
    public void UpdatingReplacesLinksAndSupportsClearingIndividualFields()
    {
        Store.Save(Server, 42, new("https://example.test/jira", "https://example.test/notes", @"C:\Kits"));
        var updated = new ReleaseLinks("", "https://example.test/notes2", "https://example.test/kit.zip");
        Store.Save(Server, 42, updated);
        Assert.Equal(updated, Store.Load(Server, 42));
    }

    [Fact]
    public void SavingAllBlankDeletesOnlySelectedAssociation()
    {
        Store.Save(Server, 42, new("https://example.test/jira"));
        Store.Save(Server, 43, new("https://example.test/other"));
        Store.Save(Server, 42, new("  ", "", " "));
        Assert.True(Store.Load(Server, 42).IsEmpty);
        Assert.False(Store.Load(Server, 43).IsEmpty);
    }

    [Fact]
    public void InvalidUpdateDoesNotReplaceExistingLinks()
    {
        var old = new ReleaseLinks("https://example.test/jira");
        Store.Save(Server, 42, old);
        Assert.Throws<ArgumentException>(() => Store.Save(Server, 42, new("javascript:alert(1)")));
        Assert.Equal(old, Store.Load(Server, 42));
    }

    [Fact]
    public void ParameterizedStoragePreservesQuotesAndTrimsWhitespace()
    {
        var links = new ReleaseLinks(" https://example.test/jira?title=it's%20ready ",
            "https://example.test/notes?version=1.2.3&state=done", @"C:\Kits\it's ready.zip");
        Store.Save(Server, 42, links);
        Assert.Equal(links with { JiraRelease = links.JiraRelease.Trim() }, Store.Load(Server, 42));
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
        Assert.Throws<ArgumentOutOfRangeException>(() => Store.Save(Server, 0, new()));
        Assert.Throws<ArgumentOutOfRangeException>(() => Store.Load(Server, -1));
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
