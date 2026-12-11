using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BadWolfTeamCity.Wpf;

public partial class DownloadsWindow : Window
{
    private readonly ArtifactDownloadManager _manager;
    private bool _initialized;
    private ArtifactDownloadItem? Selected => DownloadsGrid.SelectedItem as ArtifactDownloadItem;

    internal DownloadsWindow(ArtifactDownloadManager manager)
    {
        _manager = manager;
        InitializeComponent();
        DownloadsGrid.ItemsSource = manager.Items;
        _manager.Changed += UpdateButtons;
        _initialized = true;
        UpdateButtons();
    }

    private void Selection_Changed(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        if (!_initialized) return;
        var selected = Selected;
        CancelButton.IsEnabled = selected?.CanCancel == true;
        OpenButton.IsEnabled = selected?.State == ArtifactDownloadState.Completed;
        FolderButton.IsEnabled = selected is not null;
        RemoveButton.IsEnabled = selected is { IsActive: false };
        ClearButton.IsEnabled = _manager.Items.Any(i => !i.IsActive);
        StatusText.Text = $"{_manager.ActiveCount} active / {_manager.Items.Count} download(s)" +
            (selected is null ? "" : "\n" + selected.Destination +
                (selected.Error.Length > 0 ? "\n" + selected.Error : ""));
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    { if (Selected is { } item) _manager.Cancel(item); }

    private void Open_Click(object sender, RoutedEventArgs e) => OpenSelected();

    private void OpenSelected()
    {
        if (Selected is not { State: ArtifactDownloadState.Completed } item) return;
        try
        {
            if (!File.Exists(item.Destination)) throw new FileNotFoundException("The downloaded file no longer exists.", item.Destination);
            Process.Start(new ProcessStartInfo(item.Destination) { UseShellExecute = true });
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void File_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(DownloadsGrid, source) is DataGridRow)
            OpenSelected();
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item) return;
        try
        {
            var directory = Path.GetDirectoryName(item.Destination)!;
            if (item.State == ArtifactDownloadState.Completed && File.Exists(item.Destination))
                Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + item.Destination + "\"") { UseShellExecute = true });
            else if (Directory.Exists(directory))
                Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true });
            else throw new DirectoryNotFoundException("The destination folder no longer exists.");
        }
        catch (Exception ex) { StatusText.Text = ex.Message; }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    { if (Selected is { } item) _manager.Remove(item); }

    private void Clear_Click(object sender, RoutedEventArgs e) => _manager.ClearFinished();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closed(object? sender, EventArgs e)
    {
        _initialized = false;
        _manager.Changed -= UpdateButtons;
    }
}
