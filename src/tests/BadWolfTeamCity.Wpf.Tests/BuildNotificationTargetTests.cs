using Microsoft.Toolkit.Uwp.Notifications;
using Xunit;

namespace BadWolfTeamCity.Wpf.Tests;

public sealed class BuildNotificationTargetTests
{
    [Fact]
    public void ParsesNativeToastArgumentsAndMatchesOnlyExactServerContext()
    {
        var toast = new ToastContentBuilder().AddText("Build finished")
            .AddArgument("action", "select-build")
            .AddArgument("server", "https://example.test/ci")
            .AddArgument("project", "Parent_Child")
            .AddArgument("build", "42");
        Assert.True(BuildNotificationTarget.TryParse(toast.GetToastContent().Launch, out var target));
        Assert.NotNull(target);
        Assert.Equal("Parent_Child", target.ProjectId);
        Assert.Equal(42L, target.BuildId);
        Assert.True(target.MatchesServer("https://example.test/ci/"));
        Assert.False(target.MatchesServer("https://example.test/other/"));
        Assert.False(target.MatchesServer("https://other.example.test/ci/"));
    }

    [Theory]
    [InlineData("open-browser", "https://example.test", "Project", "42")]
    [InlineData("select-build", "http://example.test", "Project", "42")]
    [InlineData("select-build", "https://user:pass@example.test", "Project", "42")]
    [InlineData("select-build", "https://example.test", "", "42")]
    [InlineData("select-build", "https://example.test", "Project", "0")]
    [InlineData("select-build", "https://example.test", "Project", "-1")]
    [InlineData("select-build", "https://example.test", "Project", "not-a-number")]
    public void RejectsInvalidActivation(string action, string server, string project, string id)
    {
        var toast = new ToastContentBuilder().AddText("Build")
            .AddArgument("action", action).AddArgument("server", server)
            .AddArgument("project", project).AddArgument("build", id);
        Assert.False(BuildNotificationTarget.TryParse(toast.GetToastContent().Launch, out _));
    }
}
