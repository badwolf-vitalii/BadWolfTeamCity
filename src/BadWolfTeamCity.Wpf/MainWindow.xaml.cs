using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using BadWolfTeamCity.Core;
using Microsoft.Win32;

namespace BadWolfTeamCity.Wpf;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource _lifetime = new();
    private TeamCityClient? _client;
    private ClientSettings _settings = new();
    private bool _ready;
    private bool _busy;
    private bool _closed;
    private string? _settingsWarning;
    private ICollectionView? _view;
    private TrayController? _tray;
    private WindowState _restoreState = WindowState.Normal;
    private static readonly BuildConfiguration AllConfigurations = new("", "All configurations");

    public MainWindow()
    {
        InitializeComponent();
        var version = Assembly.GetExecutingAssembly().GetName().Version;
        Header.Text = "BadWolfTeamCity  " + version?.ToString(3);
        Title = Header.Text;
        HistorySize.ItemsSource = new[] { 25, 50, 100, 250, 500 };
        try
        {
            _settings = SettingsStore.Load();
            ApplyTheme();
            ServerInput.Text = _settings.Server;
            if (_settings.EncryptedToken is { Length: > 0 } encrypted)
            {
                TokenInput.Password = SettingsStore.Decrypt(encrypted);
                RememberToken.IsChecked = true;
            }
        }
        catch (Exception ex) { StatusText.Text = "Could not load local settings: " + ex.Message; }
        HistorySize.SelectedItem = new[] { 25, 50, 100, 250, 500 }.Contains(_settings.HistorySize)
            ? _settings.HistorySize : 100;
        _ready = true;
        ApplyTheme();
        try
        {
            _tray = new TrayController(Dispatcher, RestoreFromTray, Close);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Tray unavailable: " + ex.Message;
        }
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
        ConnectionPanel.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        ConnectionToggle.Content = expanded ? "Hide connection" : "Connection...";
    }

    private void ConnectionToggle_Click(object sender, RoutedEventArgs e) =>
        SetConnectionExpanded(ConnectionPanel.Visibility != Visibility.Visible);

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        if (!_ready || _closed) return;
        if (WindowState != WindowState.Minimized)
        {
            _restoreState = WindowState;
            return;
        }
        if (_tray is null) return;
        try
        {
            // Make the restore entry available before removing the taskbar window.
            _tray.ShowIcon();
            ShowInTaskbar = false;
            Hide();
        }
        catch (Exception ex)
        {
            ShowInTaskbar = true;
            if (!IsVisible) Show();
            StatusText.Text = "Could not minimize to tray: " + ex.Message;
        }
    }

    private void RestoreFromTray()
    {
        if (_closed) return;
        ShowInTaskbar = true;
        WindowState = _restoreState;
        if (!IsVisible) Show();
        Activate();
        _tray?.HideIcon();
    }

    private async Task RunAsync(string message, Func<CancellationToken, Task> action)
    {
        if (!_ready || _busy || _closed) return;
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
                SelectionControls.IsEnabled = _client is not null;
                BusyIndicator.Visibility = Visibility.Collapsed;
                if (_settingsWarning is not null) StatusText.Text += " | " + _settingsWarning;
                UpdateButtons();
            }
        }
    }

    // Changing either credential disconnects the current session. A token entered
    // for the previous URL is never automatically sent to a different server.
    private void Server_Changed(object sender, TextChangedEventArgs e) => InvalidateConnection(clearToken: true);
    private void Token_Changed(object sender, RoutedEventArgs e) => InvalidateConnection(clearToken: false);

    private void InvalidateConnection(bool clearToken)
    {
        if (!_ready || _busy || _closed) return;
        _ready = false;
        try
        {
            if (clearToken) TokenInput.Clear();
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

    private Task ConnectAsync() => RunAsync("Connecting to TeamCity...", async ct =>
    {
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

    private async Task LoadConfigurationsAsync(string? preferred, CancellationToken ct)
    {
        ClearBuilds();
        Configurations.ItemsSource = null;
        if (_client is null || Projects.SelectedItem is not TeamCityProject project) return;
        var configurations = await _client.GetConfigurationsAsync(project.Id, ct);
        ct.ThrowIfCancellationRequested();
        var options = new[] { AllConfigurations }.Concat(configurations).ToArray();
        Configurations.ItemsSource = options;
        Configurations.SelectedItem = options.FirstOrDefault(c => c.Id == preferred) ?? AllConfigurations;
        await LoadBuildsAsync(ct);
    }

    private async Task LoadBuildsAsync(CancellationToken ct)
    {
        ClearBuilds();
        if (_client is null || Projects.SelectedItem is not TeamCityProject project) return;
        var config = Configurations.SelectedItem as BuildConfiguration;
        var rows = await _client.GetBuildsAsync(project.Id,
            string.IsNullOrEmpty(config?.Id) ? null : config.Id,
            HistorySize.SelectedItem is int size ? size : 100, ct);
        ct.ThrowIfCancellationRequested();
        BuildGrid.ItemsSource = rows;
        _view = CollectionViewSource.GetDefaultView(rows);
        _view.Filter = MatchesFilter;
        ShowCount();
    }

    private async void Project_Changed(object sender, SelectionChangedEventArgs e) =>
        await RunAsync("Loading configurations...", async ct =>
        {
            await LoadConfigurationsAsync(null, ct);
            SaveSettings();
        });

    private async void Configuration_Changed(object sender, SelectionChangedEventArgs e) => await RefreshAsync();
    private async void History_Changed(object sender, SelectionChangedEventArgs e) => await RefreshAsync();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private Task RefreshAsync() => _client is null ? Task.CompletedTask :
        RunAsync("Loading builds...", async ct =>
        {
            if (Configurations.ItemsSource is null) await LoadConfigurationsAsync(null, ct);
            else await LoadBuildsAsync(ct);
            SaveSettings();
        });

    private void ClearBuilds()
    {
        _view = null;
        BuildGrid.ItemsSource = null;
        UpdateButtons();
    }

    private bool MatchesFilter(object item)
    {
        if (item is not TeamCityBuild b) return false;
        var filter = FilterInput.Text.Trim();
        return filter.Length == 0 || new[] { b.Configuration, b.Version, b.Number, b.Branch, b.Status,
            b.State, b.Id.ToString(), b.Revision }.Any(s => s.Contains(filter, StringComparison.OrdinalIgnoreCase));
    }

    private void ShowCount()
    {
        if (_view is not null) StatusText.Text = $"{_view.Cast<object>().Count()} / {(BuildGrid.ItemsSource?.Cast<object>().Count() ?? 0)} builds shown";
    }

    private void Filter_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_ready || _view is null) return;
        _view.Refresh();
        if (!_busy) ShowCount();
        UpdateButtons();
    }

    private void UpdateButtons()
    {
        if (!_ready) return;
        OpenButton.IsEnabled = !_busy && _client is not null && BuildGrid.SelectedItem is TeamCityBuild;
        ArtifactsButton.IsEnabled = !_busy && _client is not null &&
            BuildGrid.SelectedItem is TeamCityBuild { State: "finished" or "running" };
        ReleaseButton.IsEnabled = !_busy && _client is not null &&
            BuildGrid.SelectedItem is TeamCityBuild { Id: > 0 };
        ExportButton.IsEnabled = !_busy && _view?.IsEmpty == false;
    }

    private void Build_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();
    private void Open_Click(object sender, RoutedEventArgs e) => OpenBuild();
    private void Build_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(BuildGrid, source) is DataGridRow) OpenBuild();
    }

    private void OpenBuild()
    {
        if (_busy || _client is null || BuildGrid.SelectedItem is not TeamCityBuild build) return;
        try { Process.Start(new ProcessStartInfo(_client.BuildPage(build.Id).AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "Could not open build: " + ex.Message; }
    }

    private void Artifacts_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _client is null || BuildGrid.SelectedItem is not TeamCityBuild build) return;
        var window = new ArtifactsWindow(_client, build) { Owner = this };
        window.ShowDialog();
    }

    private void Release_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _client is null || BuildGrid.SelectedItem is not TeamCityBuild build || build.Id <= 0) return;
        try
        {
            var database = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "BadWolfTeamCity", "releases.sqlite3");
            var store = new ReleaseStore(database);
            var dialog = new ReleaseWindow(store, _client.Server.AbsoluteUri, build) { Owner = this };
            if (dialog.ShowDialog() == true) StatusText.Text = "Release links saved.";
        }
        catch (Exception ex) { StatusText.Text = "Could not open release details: " + ex.Message; }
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
        if (_client is null) return;
        try
        {
            var settings = new ClientSettings
            {
                Server = _client.Server.AbsoluteUri,
                EncryptedToken = RememberToken.IsChecked == true ? SettingsStore.Encrypt(TokenInput.Password.Trim()) : null,
                ProjectId = (Projects.SelectedItem as TeamCityProject)?.Id,
                ConfigurationId = (Configurations.SelectedItem as BuildConfiguration)?.Id,
                HistorySize = HistorySize.SelectedItem is int count ? count : 100,
                DarkTheme = _settings.DarkTheme
            };
            SettingsStore.Save(settings);
            _settings = settings;
        }
        catch (Exception ex) { _settingsWarning = "Could not save local settings: " + ex.Message; }
    }

    private void RememberToken_Unchecked(object sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        try
        {
            _settings = _settings with { EncryptedToken = null };
            SettingsStore.Save(_settings);
        }
        catch (Exception ex) { StatusText.Text = "Could not remove the stored token: " + ex.Message; }
    }

    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F3) { FilterInput.Focus(); FilterInput.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.F5)
        {
            e.Handled = true;
            if (_client is null) await ConnectAsync(); else await RefreshAsync();
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        _closed = true;
        _tray?.Dispose();
        _tray = null;
        _lifetime.Cancel();
        _client?.Dispose();
        _lifetime.Dispose();
    }
}
