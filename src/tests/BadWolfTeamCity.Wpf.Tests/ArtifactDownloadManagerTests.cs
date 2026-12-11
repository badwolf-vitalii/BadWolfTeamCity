using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using BadWolfTeamCity.Core;
using Xunit;

namespace BadWolfTeamCity.Wpf.Tests;

public sealed class ArtifactDownloadManagerTests
{
    private static readonly TeamCityBuild Build = new(42, "App", "Application", "2.3.4", "main", "SUCCESS", "finished",
        null, null, null, "");
    private static readonly TeamCityArtifact Artifact = new("artifact.zip", 10, "/app/rest/builds/id:42/artifacts/content/artifact.zip", null);

    [Fact]
    public Task MultipleDownloadsCanBeManagedIndependentlyAndFinishedEntriesDoNotDeleteFiles() =>
        RunOnDispatcherAsync(async () =>
        {
            using var root = new TestDirectory();
            var manager = new ArtifactDownloadManager(Dispatcher.CurrentDispatcher);
            var firstPath = Path.Combine(root.Path, "first.zip");
            var secondPath = Path.Combine(root.Path, "second.zip");
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var first = manager.Start(Build, Artifact, firstPath, async (progress, token) =>
            {
                progress.Report(new ArtifactDownloadProgress(5, 10));
                started.SetResult();
                await finish.Task.WaitAsync(token);
                await File.WriteAllBytesAsync(firstPath, new byte[10], token);
                progress.Report(new ArtifactDownloadProgress(10, 10));
            });
            var second = manager.Start(Build, Artifact, secondPath, (_, token) => Task.Delay(Timeout.Infinite, token));
            await started.Task;
            await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            Assert.Equal(2, manager.ActiveCount);
            Assert.Equal(50d, first.Percent);
            Assert.Same(manager.Items, manager.Items);
            Assert.Throws<InvalidOperationException>(() => manager.Start(Build, Artifact, firstPath, (_, _) => Task.CompletedTask));

            manager.Remove(first);
            Assert.Equal(2, manager.Items.Count);
            manager.Cancel(second);
            await second.Completion;
            Assert.Equal(ArtifactDownloadState.Cancelled, second.State);
            Assert.Equal(1, manager.ActiveCount);
            Assert.Equal(ArtifactDownloadState.Downloading, first.State);
            manager.ClearFinished();
            Assert.Same(first, Assert.Single(manager.Items));
            finish.SetResult();
            await first.Completion;
            Assert.Equal(ArtifactDownloadState.Completed, first.State);
            Assert.Equal(100d, first.Percent);
            Assert.Equal(0, manager.ActiveCount);
            manager.Remove(first);
            Assert.Empty(manager.Items);
            Assert.True(File.Exists(firstPath));
        });

    [Fact]
    public Task StopWaitsForCleanupRejectsNewDownloadsAndCanResumeAccepting() =>
        RunOnDispatcherAsync(async () =>
        {
            using var root = new TestDirectory();
            var manager = new ArtifactDownloadManager(Dispatcher.CurrentDispatcher);
            var path = Path.Combine(root.Path, "file.zip");
            var partial = path + ".part";
            File.WriteAllText(path, "existing");
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var item = manager.Start(Build, Artifact, path, async (_, token) =>
            {
                File.WriteAllText(partial, "partial");
                started.SetResult();
                try { await Task.Delay(Timeout.Infinite, token); }
                finally
                {
                    cancelling.SetResult();
                    await allowCleanup.Task;
                    File.Delete(partial);
                }
            });
            await started.Task;
            var stop = manager.StopAsync();
            await cancelling.Task;
            Assert.False(stop.IsCompleted);
            Assert.Equal(ArtifactDownloadState.Cancelling, item.State);
            Assert.Throws<InvalidOperationException>(() => manager.Start(Build, Artifact,
                Path.Combine(root.Path, "another.zip"), (_, _) => Task.CompletedTask));
            allowCleanup.SetResult();
            await stop;
            Assert.Equal(ArtifactDownloadState.Cancelled, item.State);
            Assert.False(File.Exists(partial));
            Assert.Equal("existing", File.ReadAllText(path));
            Assert.Equal(0, manager.ActiveCount);
            manager.AllowNewDownloads();
            var retry = manager.Start(Build, Artifact, path, (_, _) => Task.FromException(new IOException("network failed")));
            await retry.Completion;
            Assert.Equal(ArtifactDownloadState.Failed, retry.State);
            Assert.Equal("network failed", retry.Error);
        });

    private static Task RunOnDispatcherAsync(Func<Task> scenario)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                dispatcher.BeginInvoke(new Action(async () =>
                {
                    try { await scenario(); completed.TrySetResult(); }
                    catch (Exception ex) { completed.TrySetException(ex); }
                    finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                }));
                Dispatcher.Run();
            }
            catch (Exception ex) { completed.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private sealed class TestDirectory : IDisposable
    {
        internal string Path { get; } = Directory.CreateTempSubdirectory("artifact-download-test-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
