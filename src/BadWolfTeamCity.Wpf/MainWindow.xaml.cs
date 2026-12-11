using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using BadWolfTeamCity.Core;
using Microsoft.Win32;

namespace BadWolfTeamCity.Wpf;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ArtifactDownloadManager _downloads = new(Dispatcher.CurrentDispatcher);
    private DownloadsWindow? _downloadsWindow;
    private bool _exitPending;
    private BuildNotificationTarget? _pendingNotification;
    private bool _handlingNotification;
    private bool _notificationConnectAttempted;
    private long? _pinnedNotificationBuildId;
    private TeamCityClient? _client;
    private ClientSettings _settings = new();
    private bool _ready;
    private bool _busy;
    private bool _closed;
    private string? _settingsWarning;
    private ICollectionView? _view;
    private ObservableCollection<TeamCityBuild>? _buildRows;
    private bool _releaseCountsAvailable;
    private string? _releaseWarning;
    private bool _startupLoaded;
    private string? _offlineServer;
    private IReadOnlyList<CachedProject> _cachedProjects = [];
    private bool IsOffline => _settings.ReleaseDatabaseReadOnly;
    private string? ActiveServer => IsOffline ? _offlineServer : _client?.Server.AbsoluteUri;
    private ReleaseStore CreateReleaseStore() => SettingsStore.CreateReleaseStore(
        _settings.ReleaseDatabasePath, _settings.ReleaseDatabaseReadOnly);
    private TrayController? _tray;
    private readonly DispatcherTimer _monitorTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    private MonitorSession? _monitor;
    private bool _monitorPollRunning;
    private sealed class MonitorSession(TeamCityClient client, TeamCityProject project)
    {
        internal TeamCityClient Client { get; } = client;
        internal TeamCityProject Project { get; } = project;
        internal BuildMonitorTracker Tracker { get; } = new();
        internal CancellationTokenSource Cancellation { get; } = new();
    }
    private readonly TrayWindowRestorer _trayWindow;
    private static readonly BuildConfiguration AllConfigurations = new("", "All configurations");

    public MainWindow()
    {
        InitializeComponent();
        _trayWindow = new TrayWindowRestorer(this);
        _downloads.Changed += UpdateDownloadsButton;
        Activated += (_, _) => SchedulePendingNotification();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        Header.Text = "BadWolfTeamCity  " + version?.ToString(3);
        Title = Header.Text;
        HistorySize.ItemsSource = new[] { 25, 50, 100, 250, 500 };
        try
        {
            _settings = SettingsStore.Load();
            ApplyTheme();
            ServerInput.Text = _settings.Server;
            try
            {
                var token = IsOffline ? null : SettingsStore.LoadToken(_settings.Server);
                if (!string.IsNullOrEmpty(token))
                {
                    TokenInput.Password = token;
                    RememberToken.IsChecked = true;
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = "Could not load the saved token. Enter your own access token. " + ex.Message;
            }
        }
        catch (Exception ex) { StatusText.Text = "Could not load local settings: " + ex.Message; }
        HistorySize.SelectedItem = new[] { 25, 50, 100, 250, 500 }.Contains(_settings.HistorySize)
            ? _settings.HistorySize : 100;
        // Offline viewers start with releases only; manual changes remain
        // in effect for this session, including after F5 and project changes.
        OnlyReleasedBuilds.IsChecked = IsOffline;
        _ready = true;
        ApplyTheme();
        UpdateDatabaseLabel();
        _monitorTimer.Tick += MonitorTimer_Tick;
        ApplyAccessMode();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_startupLoaded) return;
        _startupLoaded = true;
        if (IsOffline) await RefreshAsync();
        SchedulePendingNotification();
    }

    private void ApplyAccessMode()
    {
        ConnectionToggle.Visibility = IsOffline ? Visibility.Collapsed : Visibility.Visible;
        TeamCityBrandLink.Visibility = IsOffline ? Visibility.Collapsed : Visibility.Visible;
        OpenButton.Visibility = IsOffline ? Visibility.Collapsed : Visibility.Visible;
        ArtifactsButton.Visibility = IsOffline ? Visibility.Collapsed : Visibility.Visible;
        DownloadsButton.Visibility = IsOffline ? Visibility.Collapsed : Visibility.Visible;
        if (IsOffline)
        {
            _downloadsWindow?.Close();
            _downloads.ClearFinished();
            _pendingNotification = null;
        }
        else _downloads.AllowNewDownloads();
        UpdateDownloadsButton();
        if (IsOffline)
        {
            SetConnectionExpanded(false);
            ServerVersion.Text = "Offline / read-only";
        }
        else
        {
            SetConnectionExpanded(_client is null);
            if (_client is null) ServerVersion.Text = "Not connected";
        }
        MonitorStatus.Visibility = IsOffline ? Visibility.Collapsed : Visibility.Visible;
        if (IsOffline)
        {
            StopMonitoring();
            _tray?.Dispose();
            _tray = null;
        }
        else if (_tray is null)
        {
            try
            {
                _tray = new TrayController(Dispatcher, RestoreFromTray, Close, OpenDownloadsFromTray, ActivateBuildNotification);
                _tray.ShowIcon();
            }
            catch (Exception ex) { StatusText.Text = "Tray unavailable: " + ex.Message; }
        }
        UpdateButtons();
    }

    private void ApplyTheme()
    {
        ThemeManager.Apply(_settings.DarkTheme);
        ThemeToggle.Content = _settings.DarkTheme ? "☀ Light" : "☾ Dark";
    }

    private void ThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings = _settings with { DarkTheme = !_settings.DarkTheme };
        ApplyTheme();
        try { SettingsStore.Save(_settings); }
        catch (Exception ex) { StatusText.Text = "Could not save theme: " + ex.Message; }
    }

    private void SetConnectionExpanded(bool expanded)
    {
        ConnectionPanel.Visibility = expanded && !IsOffline ? Visibility.Visible : Visibility.Collapsed;
        ConnectionToggle.Content = expanded ? "Hide connection" : "Connection...";
    }

    private void TeamCityBrandLink_Click(object sender, RoutedEventArgs e)
    {
        if (IsOffline) return;
        try
        {
            Process.Start(new ProcessStartInfo("https://www.jetbrains.com/teamcity/") { UseShellExecute = true });
        }
        catch (Exception ex) { StatusText.Text = "Could not open the TeamCity website: " + ex.Message; }
    }

    private void ConnectionToggle_Click(object sender, RoutedEventArgs e) =>
        SetConnectionExpanded(ConnectionPanel.Visibility != Visibility.Visible);

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (!_ready || _closed) return;
        try
        {
            _trayWindow.HandleStateChanged(!IsOffline && _tray is not null, () => _tray?.ShowIcon());
        }
        catch (Exception ex) { StatusText.Text = "Could not minimize to tray: " + ex.Message; }
    }

    private async void RestoreFromTray()
    {
        if (_closed) return;
        try { await _trayWindow.RestoreAsync(); }
        catch (Exception ex)
        {
            if (!_closed) StatusText.Text = "Could not restore from tray: " + ex.Message;
            Debug.WriteLine("Tray restore: " + ex);
        }
    }

    private async Task RunAsync(string message, Func<CancellationToken, Task> action)
    {
        if (!_ready || _busy || _closed || _exitPending) return;
        _busy = true;
        ConnectionControls.IsEnabled = false;
        SelectionControls.IsEnabled = false;
        BusyIndicator.Visibility = Visibility.Visible;
        _settingsWarning = null;
        StatusText.Text = message;
        UpdateButtons();
        try { await action(_lifetime.Token); }
        catch (OperationCanceledException) when (_closed) { }
        catch (OperationCanceledException) { StatusText.Text = "The request timed out. Check network/VPN access."; }
        catch (Exception ex)
        {
            if (!_closed) StatusText.Text = ex.Message;
        }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                ConnectionControls.IsEnabled = true;
                SelectionControls.IsEnabled = IsOffline || _client is not null;
                BusyIndicator.Visibility = Visibility.Collapsed;
                if (_settingsWarning is not null) StatusText.Text += " | " + _settingsWarning;
                UpdateButtons();
                EnsureMonitoring();
                SchedulePendingNotification();
            }
        }
    }

    // Changing either credential disconnects the current session. A token entered
    // for the previous URL is never automatically sent to a different server.
    private void Server_Changed(object sender, TextChangedEventArgs e) => InvalidateConnection(clearToken: true);
    private void Token_Changed(object sender, RoutedEventArgs e) => InvalidateConnection(clearToken: false);

    private void InvalidateConnection(bool clearToken)
    {
        if (!_ready || _busy || _closed || IsOffline) return;
        _ready = false;
        try
        {
            if (clearToken) TokenInput.Clear();
            StopMonitoring();
            _client?.Dispose();
            _client = null;
            ServerVersion.Text = "Not connected";
            Projects.ItemsSource = null;
            Configurations.ItemsSource = null;
            ClearBuilds();
            SelectionControls.IsEnabled = false;
            StatusText.Text = clearToken
                ? "Server changed. Enter its access token and connect."
                : "Click Connect to authenticate.";
        }
        finally
        {
            _ready = true;
            UpdateButtons();
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e) => await ConnectAsync();

    private Task ConnectAsync() => IsOffline ? RefreshAsync() : RunAsync("Connecting to TeamCity...", async ct =>
    {
        StopMonitoring();
        SetConnectionExpanded(true);
        ClearBuilds();
        Projects.ItemsSource = null;
        Configurations.ItemsSource = null;
        _client?.Dispose();
        _client = null;
        ServerVersion.Text = "Not connected";
        var candidate = new TeamCityClient(ServerInput.Text, TokenInput.Password.Trim());
        try
        {
            var version = await candidate.GetVersionAsync(ct);
            var projects = await candidate.GetProjectsAsync(ct);
            ct.ThrowIfCancellationRequested();
            _client = candidate;
            ServerVersion.Text = "TeamCity " + version;
            Projects.ItemsSource = projects;
            var sameServer = Uri.TryCreate(_settings.Server, UriKind.Absolute, out var old)
                && old.AbsoluteUri.TrimEnd('/') == candidate.Server.AbsoluteUri.TrimEnd('/');
            Projects.SelectedItem = (sameServer ? projects.FirstOrDefault(p => p.Id == _settings.ProjectId) : null)
                ?? projects.FirstOrDefault();
            await LoadConfigurationsAsync(sameServer ? _settings.ConfigurationId : null, ct);
            if (projects.Count == 0) StatusText.Text = "Connected. No accessible projects.";
            SaveSettings();
            SetConnectionExpanded(false);
            if (IsVisible && IsActive) FilterInput.Focus();
        }
        catch
        {
            if (!ReferenceEquals(_client, candidate)) candidate.Dispose();
            throw;
        }
    });

    private async Task LoadConfigurationsAsync(string? preferred, CancellationToken ct, TeamCityBuild? includeBuild = null)
    {
        ClearBuilds();
        Configurations.ItemsSource = null;
        if (Projects.SelectedItem is not TeamCityProject project) return;
        IReadOnlyList<BuildConfiguration> configurations;
        if (IsOffline)
            configurations = _cachedProjects.FirstOrDefault(p => p.Project.Id == project.Id)?.Configurations ?? [];
        else
        {
            if (_client is null) return;
            configurations = await _client.GetConfigurationsAsync(project.Id, ct);
            ct.ThrowIfCancellationRequested();
        }
        var options = new[] { AllConfigurations }.Concat(configurations).ToArray();
        Configurations.ItemsSource = options;
        Configurations.SelectedItem = options.FirstOrDefault(c => c.Id == preferred) ?? AllConfigurations;
        await LoadBuildsAsync(ct, includeBuild);
    }

    private async Task LoadBuildsAsync(CancellationToken ct, TeamCityBuild? includeBuild = null)
    {
        ClearBuilds();
        if (ActiveServer is not { } server || Projects.SelectedItem is not TeamCityProject project) return;
        var config = Configurations.SelectedItem as BuildConfiguration;
        var configurationId = string.IsNullOrEmpty(config?.Id) ? null : config.Id;
        var size = HistorySize.SelectedItem is int count ? count : 100;
        IReadOnlyList<TeamCityBuild> rows;
        string? publicationWarning = null;
        if (IsOffline)
        {
            var catalog = new BuildCatalogStore(CreateReleaseStore());
            rows = await Task.Run(() => catalog.GetBuilds(server, project.Id, configurationId, size), ct);
            ct.ThrowIfCancellationRequested();
        }
        else
        {
            if (_client is null) return;
            rows = await _client.GetBuildsAsync(project.Id, configurationId, size, ct);
            ct.ThrowIfCancellationRequested();
            rows = BuildHistoryRows.Include(rows, includeBuild);
            try
            {
                var catalog = new BuildCatalogStore(CreateReleaseStore());
                var configurations = Configurations.ItemsSource.Cast<BuildConfiguration>()
                    .Where(c => c.Id.Length != 0).ToArray();
                await Task.Run(() => catalog.Publish(server, project, configurations, rows), ct);
                ct.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { publicationWarning = "Could not publish build metadata: " + ex.Message; }
        }

        var counts = await ReadReleaseCountsAsync(server, ct);
        if (publicationWarning is not null)
            _releaseWarning = _releaseWarning is null ? publicationWarning : _releaseWarning + " | " + publicationWarning;

        _pinnedNotificationBuildId = includeBuild?.Id;
        _buildRows = new ObservableCollection<TeamCityBuild>(rows.Select(build =>
            build with { ReleaseCount = counts is null ? null : counts.GetValueOrDefault(build.Id) }));
        BuildGrid.ItemsSource = _buildRows;
        _view = CollectionViewSource.GetDefaultView(_buildRows);
        _view.Filter = MatchesFilter;
        ShowCount();
    }

    private async Task LoadOfflineCatalogAsync(CancellationToken ct)
    {
        var preferredProject = (Projects.SelectedItem as TeamCityProject)?.Id ?? _settings.ProjectId;
        var preferredConfiguration = (Configurations.SelectedItem as BuildConfiguration)?.Id ?? _settings.ConfigurationId;
        ClearBuilds();
        Projects.ItemsSource = null;
        Configurations.ItemsSource = null;
        _cachedProjects = [];
        _offlineServer = null;

        var catalog = new BuildCatalogStore(CreateReleaseStore());
        var server = _settings.Server;
        if (string.IsNullOrWhiteSpace(server))
        {
            var servers = await Task.Run(catalog.GetServers, ct);
            ct.ThrowIfCancellationRequested();
            if (servers.Count == 0)
            {
                StatusText.Text = "No published projects. An editor must connect to TeamCity and load a project first.";
                return;
            }
            if (servers.Count != 1)
            {
                StatusText.Text = "Several TeamCity servers are cached. Specify Server in settings.json.";
                return;
            }
            server = servers[0];
        }
        server = TeamCityClient.NormalizeServer(server).AbsoluteUri;
        var projects = await Task.Run(() => catalog.GetProjects(server), ct);
        ct.ThrowIfCancellationRequested();
        _offlineServer = server;
        _cachedProjects = projects;
        var options = projects.Select(p => p.Project).ToArray();
        Projects.ItemsSource = options;
        Projects.SelectedItem = options.FirstOrDefault(p => p.Id == preferredProject) ?? options.FirstOrDefault();
        if (options.Length == 0)
        {
            StatusText.Text = "No published projects for this server. An editor must load a project first.";
            return;
        }
        await LoadConfigurationsAsync(preferredConfiguration, ct);
        SaveSettings();
    }

    private async Task<IReadOnlyDictionary<long, int>?> ReadReleaseCountsAsync(string server, CancellationToken ct)
    {
        _releaseCountsAvailable = false;
        _releaseWarning = null;
        try
        {
            var store = CreateReleaseStore();
            var counts = await Task.Run(() => store.GetReleaseCounts(server), ct);
            ct.ThrowIfCancellationRequested();
            _releaseCountsAvailable = true;
            return counts;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            // No fallback to a local database: that could split the shared release history.
            _releaseWarning = "Release database unavailable: " + ex.Message;
            return null;
        }
    }

    private void UpdateDatabaseLabel()
    {
        DatabaseButton.Content = _settings.ReleaseDatabaseReadOnly ? "Database (read-only)" : "Database...";
        DatabaseButton.ToolTip = "Release database settings (F10)\n" +
            (_settings.ReleaseDatabasePath ?? SettingsStore.DefaultReleaseDatabasePath);
    }

    private async void Database_Click(object sender, RoutedEventArgs e) => await ConfigureDatabaseAsync();

    private async Task ConfigureDatabaseAsync()
    {
        if (!_ready || _busy || _closed) return;
        var wasOffline = IsOffline;
        var dialog = new DatabaseSettingsWindow(_settings.ReleaseDatabasePath, _settings.ReleaseDatabaseReadOnly) { Owner = this };
        if (dialog.ShowDialog() != true) { SchedulePendingNotification(); return; }
        if (!wasOffline && dialog.ConfiguredReadOnly && _downloads.ActiveCount > 0)
        {
            if (!ConfirmStopDownloads("Switch to read-only mode")) return;
            await RunAsync("Cancelling downloads...", _ => _downloads.StopAsync());
            if (_closed || _exitPending) return;
            if (_downloads.ActiveCount > 0) { _downloads.AllowNewDownloads(); return; }
        }
        StopMonitoring();
        try
        {
            var updated = _settings with
            {
                ReleaseDatabasePath = dialog.ConfiguredPath,
                ReleaseDatabaseReadOnly = dialog.ConfiguredReadOnly
            };
            SettingsStore.Save(updated);
            _settings = updated;
            UpdateDatabaseLabel();
        }
        catch (Exception ex)
        {
            StatusText.Text = "Could not save database settings: " + ex.Message;
            if (!IsOffline) _downloads.AllowNewDownloads();
            EnsureMonitoring();
            return;
        }

        if (IsOffline || wasOffline)
        {
            // No authenticated client or hidden token survives a mode change.
            _ready = false;
            try
            {
                _client?.Dispose();
                _client = null;
                _offlineServer = null;
                _cachedProjects = [];
                Projects.ItemsSource = null;
                Configurations.ItemsSource = null;
                ClearBuilds();
                if (wasOffline != IsOffline)
                    OnlyReleasedBuilds.IsChecked = IsOffline;
                ServerInput.Text = _settings.Server;
                TokenInput.Clear();
                RememberToken.IsChecked = false;
                if (!IsOffline)
                {
                    try
                    {
                        var token = SettingsStore.LoadToken(_settings.Server);
                        if (!string.IsNullOrEmpty(token))
                        {
                            TokenInput.Password = token;
                            RememberToken.IsChecked = true;
                        }
                    }
                    catch (Exception ex) { StatusText.Text = "Could not load the saved token: " + ex.Message; }
                }
            }
            finally { _ready = true; }
            ApplyAccessMode();
            SelectionControls.IsEnabled = IsOffline;
            if (IsOffline) await RefreshAsync();
            else StatusText.Text = "Click Connect to authenticate.";
            return;
        }

        // Publish the current project to the newly selected database without disconnecting.
        if (_client is not null) await RefreshAsync();
        else StatusText.Text = "Release database settings saved.";
    }

    private async void Project_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || _busy || _closed) return;
        StopMonitoring();
        await RunAsync("Loading configurations...", async ct =>
        {
            await LoadConfigurationsAsync(null, ct);
            SaveSettings();
        });
    }

    private async void Configuration_Changed(object sender, SelectionChangedEventArgs e) => await RefreshAsync();
    private async void History_Changed(object sender, SelectionChangedEventArgs e) => await RefreshAsync();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private Task RefreshAsync() => IsOffline
        ? RunAsync("Loading published builds from SQLite...", LoadOfflineCatalogAsync)
        : _client is null ? Task.CompletedTask :
        RunAsync("Loading builds...", async ct =>
        {
            if (Configurations.ItemsSource is null) await LoadConfigurationsAsync(null, ct);
            else await LoadBuildsAsync(ct);
            SaveSettings();
        });

    private void EnsureMonitoring()
    {
        if (_closed || IsOffline || _client is null || Projects.SelectedItem is not TeamCityProject project ||
            Configurations.ItemsSource is null)
        {
            StopMonitoring();
            return;
        }
        if (_monitor is { } current && ReferenceEquals(current.Client, _client) &&
            current.Project.Id == project.Id) return;

        StopMonitoring();
        _monitor = new MonitorSession(_client, project);
        MonitorStatus.Text = "Monitoring...";
        MonitorStatus.ToolTip = "All configurations in " + project.DisplayName;
        _monitorTimer.Start();
        _ = PollMonitorAsync();
    }

    private void StopMonitoring()
    {
        _monitorTimer.Stop();
        var previous = _monitor;
        _monitor = null;
        if (previous is not null)
        {
            previous.Cancellation.Cancel();
            previous.Cancellation.Dispose();
        }
        MonitorStatus.Text = "";
        MonitorStatus.ToolTip = null;
    }

    private async void MonitorTimer_Tick(object? sender, EventArgs e) => await PollMonitorAsync();

    private bool IsCurrentMonitor(MonitorSession session) =>
        !_closed && !IsOffline && ReferenceEquals(_monitor, session) &&
        ReferenceEquals(_client, session.Client) &&
        (Projects.SelectedItem as TeamCityProject)?.Id == session.Project.Id;

    private async Task PollMonitorAsync()
    {
        if (_monitorPollRunning || _busy || _monitor is not { } session || !IsCurrentMonitor(session)) return;
        _monitorPollRunning = true;
        var ct = session.Cancellation.Token;
        var pollStarted = DateTimeOffset.UtcNow;
        try
        {
            var observed = await session.Client.GetMonitorBuildsAsync(session.Project.Id,
                session.Tracker.FinishedSince(pollStarted), ct);
            if (!IsCurrentMonitor(session) || ct.IsCancellationRequested) return;

            var changes = session.Tracker.Observe(observed, pollStarted);
            var fallback = false;
            foreach (var change in changes)
            {
                if (_tray is null) { fallback = true; continue; }
                try
                {
                    if (!_tray.Notify(change, new BuildNotificationTarget(session.Client.Server.AbsoluteUri,
                        session.Project.Id, change.Build.Id))) fallback = true;
                }
                catch { fallback = true; }
            }

            // Update the shared catalogue even when the main window is hidden.
            // Do not write to a newly selected database after the session changed.
            IReadOnlyDictionary<long, int>? counts = null;
            string? databaseWarning = null;
            try
            {
                var store = CreateReleaseStore();
                var configurations = (Configurations.ItemsSource as IEnumerable<BuildConfiguration> ?? [])
                    .Where(c => c.Id.Length != 0).ToArray();
                var server = session.Client.Server.AbsoluteUri;
                counts = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    new BuildCatalogStore(store).Publish(server, session.Project, configurations, observed);
                    return store.GetReleaseCounts(server);
                }, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { databaseWarning = ex.Message; }

            if (!IsCurrentMonitor(session) || ct.IsCancellationRequested) return;
            MonitorStatus.Text = databaseWarning is not null ? "Monitor: cache error" :
                fallback ? "Monitor: notification issue" : "Monitoring";
            MonitorStatus.ToolTip = databaseWarning ?? (fallback
                ? "Native notifications were unavailable for at least one event. Check Windows notification settings."
                : $"All configurations in {session.Project.DisplayName}\nLast checked: {DateTime.Now:HH:mm:ss}");
            if (!_busy) ApplyMonitorRows(observed, counts);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (IsCurrentMonitor(session))
            {
                MonitorStatus.Text = "Monitor: retrying";
                MonitorStatus.ToolTip = "TeamCity monitoring failed. Will retry automatically. " + ex.Message;
            }
        }
        finally { _monitorPollRunning = false; }
    }

    private void ApplyMonitorRows(IReadOnlyList<TeamCityBuild> observed, IReadOnlyDictionary<long, int>? counts)
    {
        if (_buildRows is not { } rows || _view is null) return;
        var configuration = (Configurations.SelectedItem as BuildConfiguration)?.Id;
        var size = HistorySize.SelectedItem is int count ? count : 100;
        var selectedId = (BuildGrid.SelectedItem as TeamCityBuild)?.Id;
        var merged = rows.ToDictionary(b => b.Id);
        foreach (var build in observed)
        {
            if (!string.IsNullOrEmpty(configuration) && build.ConfigurationId != configuration) continue;
            merged.TryGetValue(build.Id, out var previous);
            // A poll that raced with F5 must not turn a finished build back into a running one.
            if (previous?.State == "finished" && build.State != "finished") continue;
            merged[build.Id] = build with { ReleaseCount = previous?.ReleaseCount ??
                (counts is null ? null : counts.GetValueOrDefault(build.Id)) };
        }

        // Keep a notification-selected older build visible until the next
        // explicit refresh/project/configuration change, even after polling.
        var desired = BuildHistoryRows.TakeRecent(merged.Values, size, _pinnedNotificationBuildId);
        if (rows.SequenceEqual(desired)) return;
        // Keep the existing collection view (including the user's sorting and filters).
        for (var i = 0; i < desired.Length; i++)
        {
            if (i < rows.Count && rows[i].Id == desired[i].Id)
            {
                if (rows[i] != desired[i]) rows[i] = desired[i];
                continue;
            }
            var existing = -1;
            for (var j = i + 1; j < rows.Count; j++)
                if (rows[j].Id == desired[i].Id) { existing = j; break; }
            if (existing >= 0)
            {
                rows.Move(existing, i);
                if (rows[i] != desired[i]) rows[i] = desired[i];
            }
            else rows.Insert(i, desired[i]);
        }
        while (rows.Count > desired.Length) rows.RemoveAt(rows.Count - 1);
        if (selectedId.HasValue)
        {
            var selected = rows.FirstOrDefault(b => b.Id == selectedId.Value);
            if (selected is not null && _view.Contains(selected)) BuildGrid.SelectedItem = selected;
        }
        ShowCount();
        UpdateButtons();
    }

    private void ClearBuilds()
    {
        _view = null;
        _buildRows = null;
        _pinnedNotificationBuildId = null;
        _releaseCountsAvailable = false;
        _releaseWarning = null;
        BuildGrid.ItemsSource = null;
        UpdateButtons();
    }

    private bool MatchesFilter(object item)
    {
        if (item is not TeamCityBuild b) return false;
        if (_releaseCountsAvailable && OnlyReleasedBuilds.IsChecked == true && !b.HasReleases)
            return false;
        var filter = FilterInput.Text.Trim();
        return filter.Length == 0 || new[] { b.Configuration, b.Version, b.Number, b.Branch, b.Status,
            b.State, b.Id.ToString(), b.Revision }.Any(s => s.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    private void ShowCount()
    {
        if (_view is null) return;
        StatusText.Text = $"{_view.Cast<object>().Count()} / {_buildRows?.Count ?? 0} builds shown";
        if (IsOffline && Projects.SelectedItem is TeamCityProject project &&
            _cachedProjects.FirstOrDefault(p => p.Project.Id == project.Id) is { } cached)
            StatusText.Text += " | Published " + cached.UpdatedUtc.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss");
        if (_releaseWarning is not null) StatusText.Text += " | " + _releaseWarning;
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e) => ApplyFilters();
    private void ReleaseFilter_Changed(object sender, RoutedEventArgs e) => ApplyFilters();

    private void ApplyFilters()
    {
        if (!_ready || _view is null) return;
        _view.Refresh();
        if (!_busy) ShowCount();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (!_ready) return;
        DatabaseButton.IsEnabled = !_busy;
        OpenButton.IsEnabled = !_busy && !IsOffline && _client is not null && BuildGrid.SelectedItem is TeamCityBuild;
        ArtifactsButton.IsEnabled = !_busy && !IsOffline && _client is not null &&
            BuildGrid.SelectedItem is TeamCityBuild { State: "finished" or "running" };
        ReleaseButton.IsEnabled = !_busy && ActiveServer is not null &&
            BuildGrid.SelectedItem is TeamCityBuild { Id: > 0 };
        OnlyReleasedBuilds.IsEnabled = !_busy && _view is not null && _releaseCountsAvailable;
        ExportButton.IsEnabled = !_busy && _view?.IsEmpty == false;
    }

    private void Build_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void Open_Click(object sender, RoutedEventArgs e) => OpenBuild();
    private async void Build_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left ||
            e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(BuildGrid, source) is not DataGridRow { Item: TeamCityBuild build })
            return;

        e.Handled = true;
        await OpenReleaseAsync(build);
    }

    private void OpenBuild()
    {
        if (_busy || IsOffline || _client is null || BuildGrid.SelectedItem is not TeamCityBuild build) return;
        try { Process.Start(new ProcessStartInfo(_client.BuildPage(build.Id).AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "Could not open build: " + ex.Message; }
    }

    private void Artifacts_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || IsOffline || _client is null || BuildGrid.SelectedItem is not TeamCityBuild build) return;
        var window = new ArtifactsWindow(_client, build, _downloads) { Owner = this };
        window.ShowDialog();
        if (window.ShowDownloadsRequested) ShowDownloads();
        SchedulePendingNotification();
    }

    private async void Release_Click(object sender, RoutedEventArgs e)
    {
        if (BuildGrid.SelectedItem is TeamCityBuild build) await OpenReleaseAsync(build);
    }

    private async Task OpenReleaseAsync(TeamCityBuild build)
    {
        if (_busy || _closed || ActiveServer is not { } server || build.Id <= 0) return;

        ReleaseStore? store = null;
        IReadOnlyList<BuildRelease>? original = null;
        await RunAsync("Loading release details...", async ct =>
        {
            var candidate = CreateReleaseStore();
            var releases = await Task.Run(() => candidate.Load(server, build.Id), ct);
            ct.ThrowIfCancellationRequested();
            store = candidate;
            original = releases;
        });

        // RunAsync has restored the controls and hidden the busy indicator.
        // Do not open the editor if loading failed or the window was closed.
        if (_closed || _busy || store is null || original is null ||
            !string.Equals(ActiveServer, server, StringComparison.Ordinal)) return;

        try
        {
            ShowCount();
            // A shared database may have changed since the build list was loaded.
            // Saving has its own progress indicator inside the release dialog.
            var dialog = new ReleaseWindow(store, server, build, original,
                store.IsReadOnly ? null : _client) { Owner = this };
            var saved = dialog.ShowDialog() == true;
            SchedulePendingNotification();
            if (_closed) return;
            UpdateReleaseCount(build.Id, saved ? dialog.SavedReleaseCount : original.Count);
            ShowCount();
        }
        catch (Exception ex)
        {
            if (!_closed) StatusText.Text = "Could not open release details: " + ex.Message;
        }
    }

    private void UpdateReleaseCount(long buildId, int count)
    {
        if (_buildRows is null || _view is null) return;
        for (var index = 0; index < _buildRows.Count; index++)
        {
            var previous = _buildRows[index];
            if (previous.Id != buildId) continue;
            var updated = previous with { ReleaseCount = count };
            _buildRows[index] = updated;
            // Keep the selection when it still passes both filters.
            // If the last release was deleted under the release filter, the row disappears.
            if (_view.Contains(updated)) BuildGrid.SelectedItem = updated;
            break;
        }
        UpdateButtons();
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _view is null || _view.IsEmpty) return;
        var dialog = new SaveFileDialog { Filter = "JSON files (*.json)|*.json", FileName = "teamcity-builds.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(_view.Cast<TeamCityBuild>().ToArray(),
                new JsonSerializerOptions { WriteIndented = true }));
            StatusText.Text = "Build history exported.";
        }
        catch (Exception ex) { StatusText.Text = "Export failed: " + ex.Message; }
    }

    private void SaveSettings()
    {
        if (ActiveServer is not { } server) return;
        try
        {
            var settings = _settings with
            {
                Server = server,
                ProjectId = (Projects.SelectedItem as TeamCityProject)?.Id,
                ConfigurationId = (Configurations.SelectedItem as BuildConfiguration)?.Id,
                HistorySize = HistorySize.SelectedItem is int count ? count : 100,
                DarkTheme = _settings.DarkTheme,
                ReleaseDatabasePath = _settings.ReleaseDatabasePath,
                ReleaseDatabaseReadOnly = _settings.ReleaseDatabaseReadOnly
            };
            SettingsStore.Save(settings);
            _settings = settings;
            if (!IsOffline)
            {
                if (RememberToken.IsChecked == true)
                    SettingsStore.RememberToken(settings.Server, TokenInput.Password.Trim());
                else
                    SettingsStore.ForgetToken();
            }
        }
        catch (Exception ex) { _settingsWarning = "Could not save settings or token: " + ex.Message; }
    }

    private void RememberToken_Unchecked(object sender, RoutedEventArgs e)
    {
        if (!_ready || IsOffline) return;
        try
        {
            SettingsStore.ForgetToken();
        }
        catch (Exception ex) { StatusText.Text = "Could not remove the stored token: " + ex.Message; }
    }

    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.J && Keyboard.Modifiers == ModifierKeys.Control && !IsOffline)
        {
            e.Handled = true;
            ShowDownloads();
        }
        else if (e.Key == Key.F10)
        {
            e.Handled = true;
            await ConfigureDatabaseAsync();
        }
        else if (e.Key == Key.F3) { FilterInput.Focus(); FilterInput.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.F5)
        {
            e.Handled = true;
            if (IsOffline || _client is not null) await RefreshAsync(); else await ConnectAsync();
        }
    }

    private void UpdateDownloadsButton()
    {
        DownloadsButton.Content = _downloads.ActiveCount > 0
            ? $"Downloads ({_downloads.ActiveCount})..." : "Downloads...";
        DownloadsButton.IsEnabled = !_exitPending && !IsOffline;
    }

    private void Downloads_Click(object sender, RoutedEventArgs e) => ShowDownloads();

    private void ShowDownloads()
    {
        if (IsOffline || _closed || _exitPending) return;
        if (_downloadsWindow is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var window = new DownloadsWindow(_downloads) { Owner = this };
        _downloadsWindow = window;
        window.Closed += (_, _) => { if (ReferenceEquals(_downloadsWindow, window)) _downloadsWindow = null; };
        window.Show();
    }

    private async void OpenDownloadsFromTray()
    {
        if (_closed || IsOffline) return;
        try
        {
            await _trayWindow.RestoreAsync();
            ShowDownloads();
        }
        catch (Exception ex) { if (!_closed) StatusText.Text = ex.Message; }
    }

    private bool ConfirmStopDownloads(string action)
    {
        var message = $"{_downloads.ActiveCount} artifact download(s) are still active.\n\n" +
            "Continue and cancel all active downloads?";
        var result = IsVisible
            ? MessageBox.Show(this, message, action, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            : MessageBox.Show(message, action, MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        return result == MessageBoxResult.Yes;
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_exitPending)
        {
            if (_downloads.ActiveCount > 0) e.Cancel = true;
            return;
        }
        if (_downloads.ActiveCount == 0) return;
        e.Cancel = true;
        if (!ConfirmStopDownloads("Exit BadWolfTeamCity")) return;
        _exitPending = true;
        UpdateDownloadsButton();
        try
        {
            await _downloads.StopAsync();
            // The first Closing event must have returned even if the last
            // download finished while the confirmation dialog was open.
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            if (!_closed) Close();
        }
        catch (Exception ex)
        {
            _exitPending = false;
            _downloads.AllowNewDownloads();
            UpdateDownloadsButton();
            StatusText.Text = "Could not stop downloads: " + ex.Message;
        }
    }

    internal async void ActivateBuildNotification(BuildNotificationTarget target)
    {
        if (_closed || _exitPending || IsOffline) return;
        _pendingNotification = target;
        _notificationConnectAttempted = false;
        try { await _trayWindow.RestoreAsync(); }
        catch (Exception ex) { Debug.WriteLine("Notification restore: " + ex); }
        SchedulePendingNotification();
    }

    private void SchedulePendingNotification()
    {
        if (_pendingNotification is null || _handlingNotification || _closed || _exitPending || IsOffline) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => _ = ProcessPendingNotificationAsync()));
    }

    private bool HasOpenModalWindow() => OwnedWindows.OfType<Window>()
        .Any(w => w.IsVisible && !ReferenceEquals(w, _downloadsWindow));

    private async Task ProcessPendingNotificationAsync()
    {
        if (_pendingNotification is not { } target || _handlingNotification || _closed ||
            _exitPending || IsOffline || _busy || !_startupLoaded || HasOpenModalWindow()) return;
        _handlingNotification = true;
        try
        {
            if (_client is null && !_notificationConnectAttempted &&
                target.MatchesServer(ServerInput.Text) && !string.IsNullOrWhiteSpace(TokenInput.Password))
            {
                _notificationConnectAttempted = true;
                await ConnectAsync();
            }
            if (_closed || IsOffline || _exitPending) return;
            if (_client is null || !target.MatchesServer(_client.Server.AbsoluteUri))
            {
                StatusText.Text = $"Connect to {target.Server} to display notification build #{target.BuildId}.";
                return;
            }
            // Never use a notification URL as an authenticated connection
            // destination. Only the already connected, matching server is used.
            if (_pendingNotification == target) _pendingNotification = null;
            await RunAsync($"Locating build #{target.BuildId}...", async ct =>
            {
                var client = _client!;
                var project = (Projects.ItemsSource as IEnumerable<TeamCityProject> ?? [])
                    .FirstOrDefault(p => p.Id == target.ProjectId);
                if (project is null)
                {
                    var projects = await client.GetProjectsAsync(ct);
                    project = projects.FirstOrDefault(p => p.Id == target.ProjectId)
                        ?? throw new InvalidOperationException("The notification's project is no longer accessible.");
                    Projects.ItemsSource = projects;
                }
                var build = await client.GetBuildAsync(target.BuildId, ct);
                ct.ThrowIfCancellationRequested();
                if ((Projects.SelectedItem as TeamCityProject)?.Id != project.Id) StopMonitoring();
                Projects.SelectedItem = project;
                // Explicit activation must find the row even if both filters
                // would hide it or the build predates the selected history size.
                FilterInput.Clear();
                OnlyReleasedBuilds.IsChecked = false;
                await LoadConfigurationsAsync(build.ConfigurationId, ct, build);
                var selected = _buildRows?.FirstOrDefault(b => b.Id == target.BuildId)
                    ?? throw new InvalidOperationException("The notification build is not in the loaded list.");
                BuildGrid.SelectedItem = selected;
                BuildGrid.ScrollIntoView(selected);
                BuildGrid.Focus();
                _ = ForegroundWindowActivator.TryActivate(this);
                SaveSettings();
            });
        }
        catch (Exception ex) { if (!_closed) StatusText.Text = "Could not display notification build: " + ex.Message; }
        finally
        {
            _handlingNotification = false;
            if (_pendingNotification is not null && _pendingNotification != target) SchedulePendingNotification();
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _closed = true;
        _downloads.Changed -= UpdateDownloadsButton;
        StopMonitoring();
        _monitorTimer.Tick -= MonitorTimer_Tick;
        _tray?.Dispose();
        _tray = null;
        _lifetime.Cancel();
        _client?.Dispose();
        _lifetime.Dispose();
    }
}
