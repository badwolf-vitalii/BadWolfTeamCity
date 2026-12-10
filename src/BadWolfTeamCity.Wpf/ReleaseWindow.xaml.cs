using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using BadWolfTeamCity.Core;

namespace BadWolfTeamCity.Wpf;

public partial class ReleaseWindow : Window
{
    private readonly ReleaseStore _store;
    private readonly string _server;
    private readonly long _buildId;
    private bool _ready;

    public ReleaseWindow(ReleaseStore store, string server, TeamCityBuild build)
    {
        _store = store;
        _server = server;
        _buildId = build.Id;
        var links = _store.Load(server, build.Id);

        InitializeComponent();
        BuildTitle.Text = $"{build.Configuration} — {build.Version}";
        BuildDetails.Text = $"Build number: {build.Number}\nBranch: {build.Branch}   |   ID: {build.Id}";
        JiraInput.Text = links.JiraRelease;
        NotesInput.Text = links.ConfluenceReleaseNotes;
        KitInput.Text = links.Kit;
        _ready = true;
        UpdateOpenButtons();
    }

    private void Window_Loaded(object sender, RoutedEventArgs e) => JiraInput.Focus();

    private void Link_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready) return;
        ErrorText.Visibility = Visibility.Collapsed;
        UpdateOpenButtons();
    }

    private void UpdateOpenButtons()
    {
        OpenJiraButton.IsEnabled = ReleaseLinks.TryWebUri(JiraInput.Text.Trim(), out _);
        OpenNotesButton.IsEnabled = ReleaseLinks.TryWebUri(NotesInput.Text.Trim(), out _);
        var kit = KitInput.Text.Trim();
        OpenKitButton.IsEnabled = ReleaseLinks.TryWebUri(kit, out _) || ReleaseLinks.TryKitPath(kit, out _);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _store.Save(_server, _buildId, new ReleaseLinks(JiraInput.Text, NotesInput.Text, KitInput.Text));
            DialogResult = true;
        }
        catch (Exception ex) { ShowError("Could not save release links: " + ex.Message); }
    }

    private void OpenJira_Click(object sender, RoutedEventArgs e) => OpenLink(JiraInput.Text);
    private void OpenNotes_Click(object sender, RoutedEventArgs e) => OpenLink(NotesInput.Text);
    private void OpenKit_Click(object sender, RoutedEventArgs e) => OpenLink(KitInput.Text, allowPath: true);

    private async void OpenLink(string input, bool allowPath = false)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        try
        {
            var value = input.Trim();
            if (ReleaseLinks.TryWebUri(value, out var uri))
            {
                Process.Start(new ProcessStartInfo(uri!.AbsoluteUri) { UseShellExecute = true });
                return;
            }
            if (!allowPath || !ReleaseLinks.TryKitPath(value, out var path))
                throw new ArgumentException("Enter a valid link.");

            // Only locate files in Explorer, never launch an executable or a script.
            // Network-share existence checks may block, so keep the dispatcher responsive.
            var target = path!;
            var isDirectory = await Task.Run(() =>
            {
                if (Directory.Exists(target)) return true;
                if (File.Exists(target)) return false;
                throw new IOException("The kit path is not accessible. Check the path and network/VPN connection.");
            });
            if (!IsVisible) return;
            var explorer = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            if (!isDirectory) explorer.ArgumentList.Add("/select," + target);
            else explorer.ArgumentList.Add(target);
            Process.Start(explorer);
        }
        catch (Exception ex) { if (IsVisible) ShowError("Could not open link: " + ex.Message); }
    }
}
