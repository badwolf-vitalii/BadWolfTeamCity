using System.IO;
using System.Windows.Threading;
using BadWolfTeamCity.Core;
using Microsoft.Toolkit.Uwp.Notifications;
using Forms = System.Windows.Forms;

namespace BadWolfTeamCity.Wpf;

internal sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private System.Drawing.Icon? _appIcon;
    private bool _restoreOnLeftMouseUp;
    private BuildNotificationTarget? _lastBalloonTarget;

    internal TrayController(Dispatcher dispatcher, Action open, Action exit, Action downloads,
        Action<BuildNotificationTarget> selectBuild)
    {
        _menu = new Forms.ContextMenuStrip();
        _icon = new Forms.NotifyIcon();
        try
        {
            var openItem = _menu.Items.Add("Open BadWolfTeamCity");
            // Let the native tray/menu input and dismissal finish before restoring.
            openItem.Click += (_, _) => dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, open);
            var downloadsItem = _menu.Items.Add("Downloads...");
            downloadsItem.Click += (_, _) => dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, downloads);
            _menu.Items.Add(new Forms.ToolStripSeparator());
            var exitItem = _menu.Items.Add("Exit");
            exitItem.Click += (_, _) => dispatcher.BeginInvoke(exit);

            var resource = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/AppIcon.ico"));
            if (resource is null) throw new InvalidOperationException("The application icon is missing.");
            using (var stream = resource.Stream)
            using (var loaded = new System.Drawing.Icon(stream))
                _appIcon = (System.Drawing.Icon)loaded.Clone();
            _icon.Icon = _appIcon;
            _icon.Text = "BadWolfTeamCity";
            _icon.ContextMenuStrip = _menu;
            _icon.BalloonTipClicked += (_, _) =>
            {
                if (_lastBalloonTarget is { } target)
                    dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => selectBuild(target)));
            };
            // NotifyIcon raises MouseDoubleClick during the second mouse-down.
            // Restoring there lets the shell's remaining click processing take
            // the foreground back. Wait for the matching left mouse-up.
            _icon.MouseDown += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left && e.Clicks < 2)
                    _restoreOnLeftMouseUp = false;
            };
            _icon.MouseDoubleClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left)
                    _restoreOnLeftMouseUp = true;
            };
            _icon.MouseUp += (_, e) =>
            {
                if (e.Button != Forms.MouseButtons.Left || !_restoreOnLeftMouseUp) return;
                _restoreOnLeftMouseUp = false;
                dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, open);
            };
        }
        catch
        {
            _icon.Dispose();
            _menu.Dispose();
            _appIcon?.Dispose();
            throw;
        }
    }

    internal void ShowIcon() => _icon.Visible = true;
    internal void HideIcon() => _icon.Visible = false;

    internal bool Notify(BuildEvent change, BuildNotificationTarget target)
    {
        var build = change.Build;
        var description = string.IsNullOrWhiteSpace(build.Branch)
            ? build.Configuration : build.Configuration + " · " + build.Branch;
        try
        {
            // Native Windows toast, retained by Notification Center according to
            // the user's notification settings. Clicking selects the build in the app.
            var toast = new ToastContentBuilder()
                .AddText(change.Title)
                .AddText(description)
                .AddText(change.Details)
                .AddArgument("action", "select-build")
                .AddArgument("server", target.Server)
                .AddArgument("project", target.ProjectId)
                .AddArgument("build", target.BuildId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var logo = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png");
            if (File.Exists(logo)) toast.AddAppLogoOverride(new Uri(logo));
            toast.Show();
            return true;
        }
        catch
        {
            // A restricted or unsupported toast environment should not stop
            // monitoring. Fall back to the existing notification-area icon.
            _lastBalloonTarget = target;
            _icon.Visible = true;
            _icon.ShowBalloonTip(5000, change.Title, description + "\n" + change.Details,
                change.Title == "Build failed" ? Forms.ToolTipIcon.Error : Forms.ToolTipIcon.Info);
            return false;
        }
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _appIcon?.Dispose();
        _appIcon = null;
    }
}
