using System.Collections.ObjectModel;
using System.ComponentModel;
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
    private readonly TeamCityClient? _artifactClient;
    private readonly IReadOnlyList<BuildRelease> _original;
    private readonly ObservableCollection<DraftRelease> _drafts;
    private DraftRelease? _selected;
    private bool _ready;
    private bool _updatingEditor;
    private bool _saving;
    public int SavedReleaseCount { get; private set; }

    // The entire dialog is a draft. Changing selection never commits or discards edits.
    private sealed class DraftRelease : INotifyPropertyChanged
    {
        private string _configuration;
        public Guid Id { get; }
        public string Configuration
        {
            get => _configuration;
            set
            {
                if (_configuration == value) return;
                _configuration = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
            }
        }
        public string DisplayName => string.IsNullOrWhiteSpace(Configuration) ? "(New release)" : Configuration;
        public string Jira { get; set; }
        public string Notes { get; set; }
        public string Kit { get; set; }

        public DraftRelease(BuildRelease release)
        {
            Id = release.Id;
            _configuration = release.Configuration;
            Jira = release.Links.JiraRelease;
            Notes = release.Links.ConfluenceReleaseNotes;
            Kit = release.Links.Kit;
        }

        public BuildRelease ToRecord() => new(Id, Configuration, new ReleaseLinks(Jira, Notes, Kit));
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public ReleaseWindow(ReleaseStore store, string server, TeamCityBuild build,
        IReadOnlyList<BuildRelease> original, TeamCityClient? artifactClient = null)
    {
        _store = store;
        _artifactClient = store.IsReadOnly ? null : artifactClient;
        _server = server;
        _buildId = build.Id;
        _original = original;
        _drafts = new ObservableCollection<DraftRelease>(_original.Select(r => new DraftRelease(r)));

        InitializeComponent();
        MakeKitButton.ToolTip = _artifactClient is null
            ? "Artifact availability cannot be checked without a TeamCity connection."
            : "Checking whether this build has downloadable artifacts...";
        BuildTitle.Text = $"{build.Configuration} — {build.Version}";
        BuildDetails.Text = $"Build number: {build.Number}\nBranch: {build.Branch}   |   ID: {build.Id}";
        if (_store.IsReadOnly)
        {
            Title = "Release — Read-only";
            AddButton.IsEnabled = false;
            DeleteButton.IsEnabled = false;
            ConfigurationInput.IsReadOnly = true;
            JiraInput.IsReadOnly = true;
            NotesInput.IsReadOnly = true;
            KitInput.IsReadOnly = true;
            SaveButton.IsDefault = false;
            SaveButton.Visibility = Visibility.Collapsed;
            MakeKitButton.Visibility = Visibility.Collapsed;
            CloseButton.Content = "Close";
            CloseButton.IsDefault = true;
            ActionHint.Text = "Read-only database";
            EmptyHint.Text = "No releases available for this build.";
        }
        _ready = true;
        ReleaseList.ItemsSource = _drafts;
        if (_drafts.Count > 0) ReleaseList.SelectedIndex = 0;
        else ShowSelected(null);
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_selected is not null) ConfigurationInput.Focus();
        else ReleaseList.Focus();

        // The dialog stays usable while artifact metadata is checked. Never
        // contact TeamCity in read-only mode. The action stays disabled until
        // kit generation is implemented, with a tooltip explaining why.
        if (_store.IsReadOnly || _artifactClient is null) return;

        using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        EventHandler cancelOnClose = (_, _) => probe.Cancel();
        Closed += cancelOnClose;
        try
        {
            var hasArtifacts = await _artifactClient.HasDownloadableArtifactsAsync(_buildId, probe.Token);
            if (IsVisible)
                MakeKitButton.ToolTip = probe.IsCancellationRequested
                    ? "Artifact availability could not be checked in time."
                    : hasArtifacts
                        ? "Kit generation will be implemented in a future version."
                        : "This build has no downloadable artifacts.";
        }
        catch (OperationCanceledException) when (probe.IsCancellationRequested)
        {
            if (IsVisible) MakeKitButton.ToolTip = "Artifact availability could not be checked in time.";
        }
        catch (Exception ex)
        {
            if (IsVisible) MakeKitButton.ToolTip = "Could not check artifact availability: " + ex.Message;
        }
        finally { Closed -= cancelOnClose; }
    }

    private void Release_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        ShowSelected(ReleaseList.SelectedItem as DraftRelease);
    }

    private void ShowSelected(DraftRelease? release)
    {
        _updatingEditor = true;
        try
        {
            _selected = release;
            EditorPanel.Visibility = release is null ? Visibility.Collapsed : Visibility.Visible;
            EmptyHint.Visibility = release is null ? Visibility.Visible : Visibility.Collapsed;
            DeleteButton.IsEnabled = !_store.IsReadOnly && release is not null;
            ConfigurationInput.Text = release?.Configuration ?? "";
            JiraInput.Text = release?.Jira ?? "";
            NotesInput.Text = release?.Notes ?? "";
            KitInput.Text = release?.Kit ?? "";
        }
        finally { _updatingEditor = false; }
        ErrorText.Visibility = Visibility.Collapsed;
        UpdateOpenButtons();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_store.IsReadOnly) return;
        var draft = new DraftRelease(new BuildRelease(Guid.NewGuid(), "", new ReleaseLinks()));
        _drafts.Add(draft);
        ReleaseList.SelectedItem = draft;
        ReleaseList.ScrollIntoView(draft);
        ConfigurationInput.Focus();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_store.IsReadOnly || _selected is not { } selected) return;
        if (MessageBox.Show(this, $"Remove release '{selected.DisplayName}' from this build? Changes are applied only after Save.",
                "Delete release", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        var index = _drafts.IndexOf(selected);
        _drafts.Remove(selected);
        if (_drafts.Count > 0) ReleaseList.SelectedIndex = Math.Min(index, _drafts.Count - 1);
        else ShowSelected(null);
    }

    private void Link_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _updatingEditor || _store.IsReadOnly || _selected is null) return;
        _selected.Configuration = ConfigurationInput.Text;
        _selected.Jira = JiraInput.Text;
        _selected.Notes = NotesInput.Text;
        _selected.Kit = KitInput.Text;
        ErrorText.Visibility = Visibility.Collapsed;
        UpdateOpenButtons();
    }

    private void UpdateOpenButtons()
    {
        OpenJiraButton.IsEnabled = _selected is not null && ReleaseLinks.TryWebUri(JiraInput.Text.Trim(), out _);
        OpenNotesButton.IsEnabled = _selected is not null && ReleaseLinks.TryWebUri(NotesInput.Text.Trim(), out _);
        var kit = KitInput.Text.Trim();
        OpenKitButton.IsEnabled = _selected is not null &&
            (ReleaseLinks.TryWebUri(kit, out _) || ReleaseLinks.TryKitPath(kit, out _));
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || _store.IsReadOnly) return;
        var records = new List<BuildRelease>(_drafts.Count);
        foreach (var draft in _drafts)
        {
            try { records.Add(draft.ToRecord().Normalize()); }
            catch (ArgumentException ex)
            {
                ReleaseList.SelectedItem = draft;
                ReleaseList.ScrollIntoView(draft);
                ShowError($"{draft.DisplayName}: {ex.Message}");
                return;
            }
        }

        _saving = true;
        ReleaseEditor.IsEnabled = false;
        ReleaseActions.IsEnabled = false;
        ErrorText.Visibility = Visibility.Collapsed;
        SaveProgress.Visibility = Visibility.Visible;
        var saved = false;
        try
        {
            await Task.Run(() => _store.Save(_server, _buildId, records, _original));
            SavedReleaseCount = records.Count;
            saved = true;
        }
        catch (Exception ex) { ShowError("Could not save releases: " + ex.Message); }
        finally
        {
            _saving = false;
            ReleaseEditor.IsEnabled = true;
            ReleaseActions.IsEnabled = true;
            SaveProgress.Visibility = Visibility.Collapsed;
        }
        if (saved) DialogResult = true;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        // Do not close the editor while a database transaction is in progress.
        if (_saving) e.Cancel = true;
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
