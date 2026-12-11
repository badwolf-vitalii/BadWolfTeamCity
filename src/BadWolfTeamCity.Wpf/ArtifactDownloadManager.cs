using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using BadWolfTeamCity.Core;

namespace BadWolfTeamCity.Wpf;

internal enum ArtifactDownloadState { Downloading, Cancelling, Completed, Cancelled, Failed }

internal sealed class ArtifactDownloadItem : INotifyPropertyChanged
{
    internal ArtifactDownloadItem(TeamCityBuild build, TeamCityArtifact artifact, string destination)
    {
        Name = artifact.Name;
        Build = build.Configuration + " | " + (build.Version.Length > 0 ? build.Version : build.Number) + " | #" + build.Id;
        Destination = destination;
        TotalBytes = artifact.Size;
    }

    public string Name { get; }
    public string Build { get; }
    public string Destination { get; }
    public long BytesReceived { get; private set; }
    public long? TotalBytes { get; private set; }
    public ArtifactDownloadState State { get; private set; } = ArtifactDownloadState.Downloading;
    public string Error { get; private set; } = "";
    public bool IsActive => State is ArtifactDownloadState.Downloading or ArtifactDownloadState.Cancelling;
    public bool CanCancel => State == ArtifactDownloadState.Downloading;
    public bool IsIndeterminate => IsActive && TotalBytes is not > 0;
    public double Percent => State == ArtifactDownloadState.Completed ? 100 :
        TotalBytes is > 0 ? Math.Clamp(100d * BytesReceived / TotalBytes.Value, 0, 100) : 0;
    public string ProgressText => TotalBytes is long total
        ? $"{FormatSize(BytesReceived)} / {FormatSize(total)}" : FormatSize(BytesReceived);
    public string Status => State == ArtifactDownloadState.Failed ? "Failed: " + Error : State.ToString();
    internal CancellationTokenSource Cancellation { get; } = new();
    internal Task Completion { get; set; } = Task.CompletedTask;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Report(ArtifactDownloadProgress progress)
    {
        if (!IsActive) return;
        BytesReceived = Math.Max(BytesReceived, progress.BytesReceived);
        TotalBytes = progress.TotalBytes ?? TotalBytes;
        Refresh();
    }

    internal void SetState(ArtifactDownloadState state, string error = "")
    {
        State = state;
        Error = error;
        if (state == ArtifactDownloadState.Completed && TotalBytes is long total)
            BytesReceived = total;
        Refresh();
    }

    private void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    private static string FormatSize(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / (1024d * 1024 * 1024):N2} GB" : bytes >= 1024L * 1024
        ? $"{bytes / (1024d * 1024):N1} MB" : bytes >= 1024 ? $"{bytes / 1024d:N1} KB" : $"{bytes:N0} B";
}

/// <summary>Owns downloads for the application session, independently of any window or current connection.</summary>
internal sealed class ArtifactDownloadManager
{
    private readonly Dispatcher dispatcher;
    private readonly ObservableCollection<ArtifactDownloadItem> _items = new();
    internal ReadOnlyObservableCollection<ArtifactDownloadItem> Items { get; }

    internal ArtifactDownloadManager(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        Items = new ReadOnlyObservableCollection<ArtifactDownloadItem>(_items);
    }
    internal int ActiveCount => _items.Count(i => i.IsActive);
    internal event Action? Changed;
    private bool _accepting = true;

    internal ArtifactDownloadItem Start(TeamCityClient client, TeamCityBuild build, TeamCityArtifact artifact, string destination)
    {
        dispatcher.VerifyAccess();
        var path = ValidateStart(artifact, destination);
        // Clone before returning to the UI; changing credentials or closing
        // the browser must not dispose an in-flight download's connection.
        var transfer = client.CreateDownloadClient();
        try
        {
            return StartCore(build, artifact, path, async (progress, token) =>
            {
                using (transfer)
                    await transfer.DownloadArtifactAsync(build.Id, artifact, path, progress, token).ConfigureAwait(false);
            });
        }
        catch { transfer.Dispose(); throw; }
    }

    internal ArtifactDownloadItem Start(TeamCityBuild build, TeamCityArtifact artifact, string destination,
        Func<IProgress<ArtifactDownloadProgress>, CancellationToken, Task> download)
    {
        dispatcher.VerifyAccess();
        return StartCore(build, artifact, ValidateStart(artifact, destination), download);
    }

    private string ValidateStart(TeamCityArtifact artifact, string destination)
    {
        if (!_accepting) throw new InvalidOperationException("Downloads are being stopped.");
        if (!artifact.CanDownload) throw new ArgumentException("Select a downloadable artifact.");
        var path = Path.GetFullPath(destination);
        if (_items.Any(i => i.IsActive && string.Equals(i.Destination, path, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("A download is already using this destination.");
        return path;
    }

    private ArtifactDownloadItem StartCore(TeamCityBuild build, TeamCityArtifact artifact, string path,
        Func<IProgress<ArtifactDownloadProgress>, CancellationToken, Task> download)
    {
        var item = new ArtifactDownloadItem(build, artifact, path);
        _items.Insert(0, item);
        // The network/disk operation owns its own cancellation and is not
        // linked to an artifact browser's lifetime.
        item.Completion = RunAsync(item, download);
        Changed?.Invoke();
        return item;
    }

    private async Task RunAsync(ArtifactDownloadItem item,
        Func<IProgress<ArtifactDownloadProgress>, CancellationToken, Task> download)
    {
        var token = item.Cancellation.Token;
        var progress = new DispatchProgress(dispatcher, item);
        ArtifactDownloadState state;
        string error = "";
        try
        {
            // Do not pass the cancellation token to Task.Run itself: the
            // delegate must execute its finally/using even if cancelled early.
            await Task.Run(() => download(progress, token)).ConfigureAwait(false);
            // A cancellation racing with the final atomic move must not
            // relabel a successfully saved file as cancelled.
            state = ArtifactDownloadState.Completed;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { state = ArtifactDownloadState.Cancelled; }
        catch (OperationCanceledException)
        { state = ArtifactDownloadState.Failed; error = "The request timed out. Check network/VPN access."; }
        catch (Exception ex)
        { state = ArtifactDownloadState.Failed; error = ex.Message; }
        await dispatcher.InvokeAsync(() =>
        {
            item.SetState(state, error);
            item.Cancellation.Dispose();
            Changed?.Invoke();
        });
    }

    private sealed class DispatchProgress(Dispatcher dispatcher, ArtifactDownloadItem item) : IProgress<ArtifactDownloadProgress>
    {
        public void Report(ArtifactDownloadProgress value)
        {
            if (!dispatcher.HasShutdownStarted)
                _ = dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() => item.Report(value)));
        }
    }

    internal void Cancel(ArtifactDownloadItem item)
    {
        dispatcher.VerifyAccess();
        if (!_items.Contains(item) || !item.CanCancel) return;
        item.SetState(ArtifactDownloadState.Cancelling);
        item.Cancellation.Cancel();
        Changed?.Invoke();
    }

    internal void Remove(ArtifactDownloadItem item)
    {
        dispatcher.VerifyAccess();
        if (item.IsActive || !_items.Remove(item)) return;
        Changed?.Invoke();
    }

    internal void ClearFinished()
    {
        dispatcher.VerifyAccess();
        foreach (var item in _items.Where(i => !i.IsActive).ToArray()) _items.Remove(item);
        Changed?.Invoke();
    }

    internal async Task StopAsync()
    {
        dispatcher.VerifyAccess();
        _accepting = false;
        var active = _items.Where(i => i.IsActive).ToArray();
        foreach (var item in active) Cancel(item);
        // Every transfer completes only after the streaming client has cleaned
        // its temporary file and disposed its independent HTTP connection.
        await Task.WhenAll(active.Select(i => i.Completion));
    }

    internal void AllowNewDownloads()
    {
        dispatcher.VerifyAccess();
        _accepting = true;
    }
}
