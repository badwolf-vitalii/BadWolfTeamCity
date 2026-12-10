using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Xunit;

namespace BadWolfTeamCity.Wpf.Tests;

public sealed class TrayWindowRestorerTests
{
    [Theory]
    [InlineData(WindowState.Normal)]
    [InlineData(WindowState.Maximized)]
    public Task RepeatedTrayRoundTripsRestoreActualNativeWindowState(WindowState state) =>
        RunOnDispatcherAsync(async () =>
        {
            var window = CreateWindow();
            var restorer = new TrayWindowRestorer(window);
            var hiddenCount = 0;
            window.StateChanged += (_, _) => restorer.HandleStateChanged(true, () => hiddenCount++);
            try
            {
                window.Show();
                window.WindowState = state;
                await SettleAsync();
                AssertRestored(window, state);

                for (var i = 1; i <= 2; i++)
                {
                    window.WindowState = WindowState.Minimized;
                    await SettleAsync();
                    Assert.False(window.IsVisible);
                    Assert.False(IsWindowVisible(new WindowInteropHelper(window).Handle));
                    Assert.Equal(i, hiddenCount);
                    Assert.True(window.ShowInTaskbar);

                    await restorer.RestoreAsync();
                    await SettleAsync();
                    AssertRestored(window, state);
                    Assert.Equal(i, hiddenCount);
                    Assert.False(window.Topmost);
                }
            }
            finally { window.Close(); }
        });

    [Fact]
    public Task MinimizeWithoutTrayRemainsVisibleToTaskbar() =>
        RunOnDispatcherAsync(async () =>
        {
            var window = CreateWindow();
            var restorer = new TrayWindowRestorer(window);
            window.StateChanged += (_, _) => restorer.HandleStateChanged(false,
                () => throw new InvalidOperationException("Must not hide in read-only mode."));
            try
            {
                window.Show();
                window.WindowState = WindowState.Minimized;
                await SettleAsync();
                Assert.True(window.IsVisible);
                Assert.True(window.ShowInTaskbar);
                Assert.True(IsIconic(new WindowInteropHelper(window).Handle));
            }
            finally { window.Close(); }
        });

    [Fact]
    public Task ReopeningVisibleWindowPreservesItsCurrentState() =>
        RunOnDispatcherAsync(async () =>
        {
            var window = CreateWindow();
            var restorer = new TrayWindowRestorer(window);
            window.StateChanged += (_, _) => restorer.HandleStateChanged(true,
                () => throw new InvalidOperationException("Unexpected minimize."));
            try
            {
                window.Show();
                window.WindowState = WindowState.Maximized;
                await SettleAsync();
                await restorer.RestoreAsync();
                AssertRestored(window, WindowState.Maximized);
            }
            finally { window.Close(); }
        });

    private static Window CreateWindow() => new()
    {
        Width = 480,
        Height = 300,
        ShowActivated = false,
        ShowInTaskbar = true,
        Title = "Tray state regression test"
    };

    private static void AssertRestored(Window window, WindowState state)
    {
        var handle = new WindowInteropHelper(window).Handle;
        Assert.NotEqual(IntPtr.Zero, handle);
        Assert.True(window.IsVisible);
        Assert.True(IsWindowVisible(handle));
        Assert.False(IsIconic(handle));
        Assert.Equal(state, window.WindowState);
        Assert.Equal(state == WindowState.Maximized, IsZoomed(handle));
        Assert.True(window.ShowInTaskbar);
    }

    private static async Task SettleAsync() =>
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);

    // WPF windows require an STA thread and a running dispatcher. No server,
    // settings file, tray shell or private provider is involved in these tests.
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

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr hWnd);
}
