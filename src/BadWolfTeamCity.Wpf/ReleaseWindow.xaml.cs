using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using BadWolfTeamCity.Core;
using BadWolfTeamCity.Kit.Abstractions;

namespace BadWolfTeamCity.Wpf;

public partial class ReleaseWindow : Window
{
    private readonly ReleaseStore _store;
    private readonly string _server;
    private readonly long _buildId;
    private readonly TeamCityBuild _build;
    // Load the optional provider lazily in an editable Release dialog.
    // Publishing does not require downloadable artifacts. Restart to replace the DLL.
    private static readonly Lazy<KitBuilderLoadResult> KitProvider = new(() =>
        KitBuilderLoader.Load(Path.Combine(AppContext.BaseDirectory, KitBuilderLoader.RelativePluginPath)));
    private IKitBuilder? _kitBuilder;
    private IKitPublisher? _kitPublisher;
    private string? _kitUnavailableReason;
    private bool _kitProbeStarted;
    private CancellationTokenSource? _kitCancellation;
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
        public string LocalKit { get; set; }
        public KitPublicationInfo? Publication { get; set; }

        public DraftRelease(BuildRelease release)
        {
            Id = release.Id;
            _configuration = release.Configuration;
            Jira = release.Links.JiraRelease;
            Notes = release.Links.ConfluenceReleaseNotes;
            Kit = release.Links.Kit;
            LocalKit = release.LocalKit;
            Publication = release.Publication;
        }

        public BuildRelease ToRecord() => new(Id, Configuration, new ReleaseLinks(Jira, Notes, Kit))
        {
            LocalKit = LocalKit,
            Publication = Publication
        };
        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public ReleaseWindow(ReleaseStore store, string server, TeamCityBuild build,
        IReadOnlyList<BuildRelease> original, TeamCityClient? artifactClient = null)
    {
        _store = store;
        _artifactClient = store.IsReadOnly ? null : artifactClient;
        _server = server;
        _buildId = build.Id;
        _build = build;
        _original = original;
        _drafts = new ObservableCollection<DraftRelease>(_original.Select(r => new DraftRelease(r)));

        InitializeComponent();
        _kitUnavailableReason = _artifactClient is null
            ? "Artifact availability cannot be checked without a TeamCity connection."
            : "Checking whether this build has downloadable artifacts...";
        UpdateMakeKitButton();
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
            LocalKitPanel.Visibility = Visibility.Collapsed;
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

        // Publishing an existing local kit must work independently of
        // TeamCity artifact availability. Never load private code in read-only.
        if (_store.IsReadOnly || _kitProbeStarted) return;
        var provider = KitProvider.Value;
        _kitPublisher = provider.Builder as IKitPublisher;
        UpdatePublishKitButton();
        if (_artifactClient is null) return;
        _kitProbeStarted = true;
        using var probe = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        EventHandler cancelOnClose = (_, _) => probe.Cancel();
        Closed += cancelOnClose;
        try
        {
            var hasArtifacts = await _artifactClient.HasDownloadableArtifactsAsync(_buildId, probe.Token);
            if (!IsVisible) return;
            if (probe.IsCancellationRequested)
                _kitUnavailableReason = "Artifact availability could not be checked in time.";
            else if (!hasArtifacts)
                _kitUnavailableReason = "This build has no downloadable artifacts.";
            else
            {
                _kitBuilder = provider.Builder;
                _kitUnavailableReason = provider.UnavailableReason;
            }
        }
        catch (OperationCanceledException) when (probe.IsCancellationRequested)
        {
            _kitUnavailableReason = "Artifact availability could not be checked in time.";
        }
        catch (Exception ex)
        {
            _kitUnavailableReason = "Could not check artifact availability: " + ex.Message;
        }
        finally
        {
            Closed -= cancelOnClose;
            if (IsVisible) UpdateMakeKitButton();
        }
    }

    private void UpdateMakeKitButton()
    {
        if (_store.IsReadOnly)
        {
            MakeKitButton.Visibility = Visibility.Collapsed;
            MakeKitButton.IsEnabled = false;
            return;
        }

        var reason = _kitCancellation is not null ? "Kit preparation is in progress."
            : _saving ? "Release changes are being saved."
            : _kitUnavailableReason
                ?? (_kitBuilder is null ? "The optional kit builder is not available."
                    : _selected is null ? "Select a release first."
                    : string.IsNullOrWhiteSpace(_selected.Configuration) ? "Enter the release configuration first."
                    : null);
        MakeKitButton.IsEnabled = reason is null;
        MakeKitButton.ToolTip = reason ?? "Prepare the local kit for the selected release.";
        UpdatePublishKitButton();
    }

    private void UpdatePublishKitButton()
    {
        if (_store.IsReadOnly) { PublishKitButton.IsEnabled = false; return; }
        var reason = _kitCancellation is not null || _saving ? "Another operation is in progress."
            : _kitPublisher is null ? "Install a compatible kit publisher and restart the application."
            : _selected is null ? "Select a release first."
            : string.IsNullOrWhiteSpace(_selected.Configuration) ? "Enter the release configuration first."
            : !ReleaseLinks.TryKitPath(LocalKitInput.Text.Trim(), out _) ? "Prepare or enter a local kit file first."
            : null;
        PublishKitButton.IsEnabled = reason is null;
        PublishKitButton.ToolTip = reason ?? "Publish the local kit to a release directory.";
    }

    private KitBuildInfo BuildInfo() => new(_server, _build.Id, _build.ConfigurationId, _build.Configuration,
        _build.Version, _build.Number, _build.Branch, _build.Revision, _build.Status, _build.State);

    private static KitReleaseInfo ReleaseInfo(BuildRelease release) => new(release.Id, release.Configuration,
        release.Links.JiraRelease, release.Links.ConfluenceReleaseNotes, release.Links.Kit);

    private async void MakeKit_Click(object sender, RoutedEventArgs e)
    {
        if (_store.IsReadOnly || _saving || _kitCancellation is not null ||
            _kitUnavailableReason is not null || _selected is not { } selected ||
            _kitBuilder is not { } builder || _artifactClient is not { } client) return;

        BuildRelease release;
        try { release = selected.ToRecord().Normalize(); }
        catch (ArgumentException ex) { ShowError(ex.Message); return; }

        using var operation = new CancellationTokenSource();
        _kitCancellation = operation;
        ReleaseEditor.IsEnabled = false;
        ReleaseActions.IsEnabled = false;
        ErrorText.Visibility = Visibility.Collapsed;
        KitProgressPanel.Visibility = Visibility.Visible;
        KitProgressText.Text = "Preparing kit...";
        CancelKitButton.Content = "Cancel preparation";
        CancelKitButton.IsEnabled = true;
        UpdateMakeKitButton();

        var progress = new Progress<string>(message =>
        {
            if (ReferenceEquals(_kitCancellation, operation))
                KitProgressText.Text = string.IsNullOrWhiteSpace(message) ? "Preparing kit..." : message;
        });

        try
        {
            var context = new KitBuildContext(
                BuildInfo(), ReleaseInfo(release),
                new KitArtifactSource(client, _buildId, operation.Token))
            {
                RelatedBuilds = new KitRelatedBuildSource(client, operation.Token)
            };

            // Run on the dispatcher so a provider may show its own UI, but it
            // must use asynchronous I/O and offload blocking or CPU-heavy work.
            var result = await builder.BuildAsync(context, progress, operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            if (result is null)
            {
                ActionHint.Text = "Kit preparation cancelled. No release changes saved.";
                return;
            }

            var updated = (release with { LocalKit = result.KitLocation, Publication = result.Publication }).Normalize();
            if (updated.LocalKit.Length == 0) throw new InvalidOperationException("The kit builder returned an empty location.");
            selected.LocalKit = updated.LocalKit;
            _updatingEditor = true;
            try { LocalKitInput.Text = updated.LocalKit; }
            finally { _updatingEditor = false; }
            selected.Publication = updated.Publication;
            UpdateOpenButtons();
            ActionHint.Text = "Local kit prepared. Publish or click Save.";
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            ActionHint.Text = "Kit preparation cancelled. No release changes saved.";
        }
        catch (Exception ex) { ShowError("Could not prepare kit: " + ex.Message); }
        finally
        {
            // End the artifact service's lifetime even if a provider retained it.
            try { operation.Cancel(); } catch (AggregateException) { }
            _kitCancellation = null;
            KitProgressPanel.Visibility = Visibility.Collapsed;
            ReleaseEditor.IsEnabled = true;
            ReleaseActions.IsEnabled = true;
            UpdateMakeKitButton();
        }
    }

    private async void PublishKit_Click(object sender, RoutedEventArgs e)
    {
        if (_store.IsReadOnly || _saving || _kitCancellation is not null ||
            _selected is not { } selected || _kitPublisher is not { } publisher) return;

        BuildRelease release;
        try { release = selected.ToRecord().Normalize(); }
        catch (ArgumentException ex) { ShowError(ex.Message); return; }
        if (!ReleaseLinks.TryKitPath(release.LocalKit, out var localPath)) return;

        using var operation = new CancellationTokenSource();
        _kitCancellation = operation;
        ReleaseEditor.IsEnabled = false;
        ReleaseActions.IsEnabled = false;
        ErrorText.Visibility = Visibility.Collapsed;
        KitProgressPanel.Visibility = Visibility.Visible;
        KitProgressText.Text = "Publishing kit...";
        CancelKitButton.Content = "Cancel publication";
        CancelKitButton.IsEnabled = true;
        UpdateMakeKitButton();

        var progress = new Progress<string>(message =>
        {
            if (ReferenceEquals(_kitCancellation, operation))
                KitProgressText.Text = string.IsNullOrWhiteSpace(message) ? "Publishing kit..." : message;
        });

        try
        {
            var result = await publisher.PublishAsync(
                new KitPublishContext(localPath!, release.Publication, BuildInfo(), ReleaseInfo(release)),
                progress, operation.Token);
            if (result is null)
            {
                ActionHint.Text = "Publication cancelled. Kit link unchanged.";
                return;
            }
            if (!ReleaseLinks.TryKitPath(result.KitDirectory, out var directory))
                throw new InvalidOperationException("The publisher did not return an absolute directory path.");
            selected.Kit = directory!;
            KitInput.Text = directory!;
            UpdateOpenButtons();
            ActionHint.Text = "Kit published. Click Save to store its folder link.";
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            ActionHint.Text = "Publication cancelled. Kit link unchanged.";
        }
        catch (Exception ex) { ShowError("Could not publish kit: " + ex.Message); }
        finally
        {
            _kitCancellation = null;
            KitProgressPanel.Visibility = Visibility.Collapsed;
            ReleaseEditor.IsEnabled = true;
            ReleaseActions.IsEnabled = true;
            UpdateMakeKitButton();
        }
    }

    private void CancelKit_Click(object sender, RoutedEventArgs e) => RequestKitCancellation();

    private void RequestKitCancellation()
    {
        if (_kitCancellation is not { } operation) return;
        CancelKitButton.IsEnabled = false;
        KitProgressText.Text = "Cancelling kit operation...";
        try { operation.Cancel(); }
        catch (AggregateException ex) { ShowError("Could not cancel kit preparation: " + ex.GetBaseException().Message); }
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
            LocalKitInput.Text = release?.LocalKit ?? "";
        }
        finally { _updatingEditor = false; }
        ErrorText.Visibility = Visibility.Collapsed;
        UpdateOpenButtons();
        UpdateMakeKitButton();
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (_store.IsReadOnly || _kitCancellation is not null || _saving) return;
        var draft = new DraftRelease(new BuildRelease(Guid.NewGuid(), "", new ReleaseLinks()));
        _drafts.Add(draft);
        ReleaseList.SelectedItem = draft;
        ReleaseList.ScrollIntoView(draft);
        ConfigurationInput.Focus();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_store.IsReadOnly || _kitCancellation is not null || _saving || _selected is not { } selected) return;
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
        if (!string.Equals(_selected.LocalKit.Trim(), LocalKitInput.Text.Trim(), StringComparison.OrdinalIgnoreCase))
            _selected.Publication = null;
        _selected.LocalKit = LocalKitInput.Text;
        ErrorText.Visibility = Visibility.Collapsed;
        UpdateOpenButtons();
        UpdateMakeKitButton();
    }

    private void UpdateOpenButtons()
    {
        OpenJiraButton.IsEnabled = _selected is not null && ReleaseLinks.TryWebUri(JiraInput.Text.Trim(), out _);
        OpenNotesButton.IsEnabled = _selected is not null && ReleaseLinks.TryWebUri(NotesInput.Text.Trim(), out _);
        var kit = KitInput.Text.Trim();
        OpenKitButton.IsEnabled = _selected is not null &&
            (ReleaseLinks.TryWebUri(kit, out _) || ReleaseLinks.TryKitPath(kit, out _));
        OpenLocalKitButton.IsEnabled = !_store.IsReadOnly && _selected is not null &&
            ReleaseLinks.TryKitPath(LocalKitInput.Text.Trim(), out _);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_saving || _kitCancellation is not null || _store.IsReadOnly) return;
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
            UpdateMakeKitButton();
        }
        if (saved) DialogResult = true;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        // Do not close the editor while a database transaction is in progress.
        if (_saving) e.Cancel = true;
        if (_kitCancellation is not null)
        {
            e.Cancel = true;
            RequestKitCancellation();
        }
    }

    private void OpenJira_Click(object sender, RoutedEventArgs e) => OpenLink(JiraInput.Text);
    private void OpenNotes_Click(object sender, RoutedEventArgs e) => OpenLink(NotesInput.Text);
    private void OpenKit_Click(object sender, RoutedEventArgs e) => OpenLink(KitInput.Text, allowPath: true);
    private void OpenLocalKit_Click(object sender, RoutedEventArgs e)
    {
        if (!_store.IsReadOnly && ReleaseLinks.TryKitPath(LocalKitInput.Text.Trim(), out _))
            OpenLink(LocalKitInput.Text, allowPath: true);
    }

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
