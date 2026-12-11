using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Toolkit.Uwp.Notifications;

namespace BadWolfTeamCity.Wpf;

public partial class App : Application
{
    private bool _toastRegistered;

    protected override void OnStartup(StartupEventArgs e)
    {
        // Register before the normal StartupUri window is loaded. A toast can
        // also activate the executable after a previous session has ended.
        try
        {
            ToastNotificationManagerCompat.OnActivated += ToastActivated;
            _toastRegistered = true;
        }
        catch (Exception ex) { Debug.WriteLine("Toast activation unavailable: " + ex.Message); }
        base.OnStartup(e);
    }

    private void ToastActivated(ToastNotificationActivatedEventArgsCompat e)
    {
        if (!BuildNotificationTarget.TryParse(e.Argument, out var target) || Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (MainWindow is MainWindow window) window.ActivateBuildNotification(target!);
        }));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_toastRegistered) ToastNotificationManagerCompat.OnActivated -= ToastActivated;
        base.OnExit(e);
    }
}
