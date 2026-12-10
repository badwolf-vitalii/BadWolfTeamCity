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
    private readonly List<Folder> _folders = new() { new("/", null) };
    private CancellationTokenSource? _operation;
    private bool _initialized;
    private bool _closeRequested;
    private sealed record Folder(string Name, string? Href);

    public ArtifactsWindow(TeamCityClient client, TeamCityBuild build)
    {
        _client = client;
        _build = build;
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
            DownloadProgress.Visibility = Visibility.Collapsed;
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
        if (item.CanDownload) await DownloadAsync();
        else if (item.CanBrowse) await BrowseAsync();
    }

    private async void Download_Click(object sender, RoutedEventArgs e) => await DownloadAsync();

    private async Task DownloadAsync()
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
        await RunAsync("Downloading " + artifact.Name + "...", async ct =>
        {
            DownloadProgress.Value = 0;
            DownloadProgress.IsIndeterminate = true;
            DownloadProgress.Visibility = Visibility.Visible;
            var progress = new Progress<ArtifactDownloadProgress>(p =>
            {
                if (_operation is null || _operation.Token != ct || ct.IsCancellationRequested) return;
                DownloadProgress.IsIndeterminate = p.TotalBytes is not > 0;
                if (p.TotalBytes is > 0)
                    DownloadProgress.Value = Math.Clamp(100d * p.BytesReceived / p.TotalBytes.Value, 0, 100);
                StatusText.Text = p.TotalBytes.HasValue
                    ? $"Downloading {artifact.Name}: {p.BytesReceived:N0} / {p.TotalBytes.Value:N0} bytes"
                    : $"Downloading {artifact.Name}: {p.BytesReceived:N0} bytes";
            });
            await _client.DownloadArtifactAsync(_build.Id, artifact, dialog.FileName, progress, ct);
            StatusText.Text = "Saved: " + dialog.FileName;
        });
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
