using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using BadWolfTeamCity.Core;
using Microsoft.Win32;

namespace BadWolfTeamCity.Wpf;

public partial class ArtifactsWindow : Window
{
    private readonly TeamCityClient _client;
    private readonly TeamCityBuild _build;
    private readonly ArtifactDownloadManager _downloads;
    internal bool ShowDownloadsRequested { get; private set; }
    private readonly List<Folder> _folders = new() { new("/", null) };
    private CancellationTokenSource? _operation;
    private bool _initialized;
    private bool _closeRequested;
    private sealed record Folder(string Name, string? Href);

    internal ArtifactsWindow(TeamCityClient client, TeamCityBuild build, ArtifactDownloadManager downloads)
    {
        _client = client;
        _build = build;
        _downloads = downloads;
        InitializeComponent();
        BuildLabel.Text = $"{build.Configuration} — {build.Number}";
        _initialized = true;
        UpdateButtons();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e) => await RefreshAsync();
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync();
    private Task RefreshAsync() => NavigateAsync(_folders.ToArray());

    private async Task RunAsync(string message, Func<CancellationToken, Task> work)
    {
        if (_operation is not null || _closeRequested) return;
        using var cts = new CancellationTokenSource();
        _operation = cts;
        StatusText.Text = message;
        UpdateButtons();
        try { await work(cts.Token); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            StatusText.Text = "Cancelled.";
        }
        catch (OperationCanceledException) { StatusText.Text = "The request timed out. Check network/VPN access."; }
        catch (Exception ex) { StatusText.Text = ex.Message; }
        finally
        {
            _operation = null;
            UpdateButtons();
            if (_closeRequested) Close();
        }
    }

    private Task NavigateAsync(IReadOnlyList<Folder> folders) =>
        RunAsync("Loading artifacts...", async ct =>
        {
            var items = await _client.GetArtifactsAsync(_build.Id, folders[^1].Href, ct);
            ct.ThrowIfCancellationRequested();
            _folders.Clear();
            _folders.AddRange(folders);
            FolderLabel.Text = "/" + string.Join("/", folders.Skip(1).Select(f => f.Name));
            FolderLabel.ToolTip = FolderLabel.Text;
            FilesGrid.ItemsSource = items;
            StatusText.Text = items.Count == 0 ? "No published artifacts in this folder." : $"{items.Count} item(s)";
        });

    private async void Back_Click(object sender, RoutedEventArgs e)
    {
        if (_folders.Count > 1) await NavigateAsync(_folders.Take(_folders.Count - 1).ToArray());
    }

    private async void Browse_Click(object sender, RoutedEventArgs e) => await BrowseAsync();

    private Task BrowseAsync() =>
        FilesGrid.SelectedItem is TeamCityArtifact { CanBrowse: true } artifact
            ? NavigateAsync(_folders.Append(new Folder(artifact.Name, artifact.ChildrenHref)).ToArray())
            : Task.CompletedTask;

    private async void File_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_operation is not null || e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(FilesGrid, source) is not DataGridRow ||
            FilesGrid.SelectedItem is not TeamCityArtifact item) return;
        if (item.CanDownload) QueueDownload();
        else if (item.CanBrowse) await BrowseAsync();
    }

    private void Download_Click(object sender, RoutedEventArgs e) => QueueDownload();

    private void QueueDownload()
    {
        if (_operation is not null || FilesGrid.SelectedItem is not TeamCityArtifact { CanDownload: true } artifact) return;
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(artifact.Name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).TrimEnd(' ', '.');
        var dialog = new SaveFileDialog
        {
            Title = "Save build artifact",
            FileName = string.IsNullOrWhiteSpace(name) ? "artifact" : name,
            Filter = "All files (*.*)|*.*",
            AddExtension = false,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            _downloads.Start(_client, _build, artifact, dialog.FileName);
            StatusText.Text = "Downloading " + artifact.Name + " in the background. Open Downloads to manage it.";
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Downloads_Click(object sender, RoutedEventArgs e)
    {
        ShowDownloadsRequested = true;
        Close();
    }

    private void Selection_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        if (!_initialized) return;
        var idle = _operation is null;
        var selected = FilesGrid.SelectedItem as TeamCityArtifact;
        BackButton.IsEnabled = idle && _folders.Count > 1;
        RefreshButton.IsEnabled = idle;
        FilesGrid.IsEnabled = idle;
        BrowseButton.IsEnabled = idle && selected?.CanBrowse == true;
        DownloadButton.IsEnabled = idle && selected?.CanDownload == true;
        DownloadsButton.IsEnabled = idle;
        CancelButton.IsEnabled = !idle && !_operation!.IsCancellationRequested;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _operation?.Cancel();
        StatusText.Text = "Cancelling...";
        UpdateButtons();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_operation is null) return;
        e.Cancel = true;
        _closeRequested = true;
        _operation.Cancel();
        StatusText.Text = "Cancelling...";
        UpdateButtons();
    }
}
