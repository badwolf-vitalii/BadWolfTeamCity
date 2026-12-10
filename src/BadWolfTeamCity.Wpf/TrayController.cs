using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace BadWolfTeamCity.Wpf;

internal sealed class TrayController : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;

    internal TrayController(Dispatcher dispatcher, Action open, Action exit)
    {
        _menu = new Forms.ContextMenuStrip();
        _icon = new Forms.NotifyIcon();
        try
        {
            var openItem = _menu.Items.Add("Open BadWolfTeamCity");
            openItem.Click += (_, _) => dispatcher.BeginInvoke(open);
            _menu.Items.Add(new Forms.ToolStripSeparator());
            var exitItem = _menu.Items.Add("Exit");
            exitItem.Click += (_, _) => dispatcher.BeginInvoke(exit);

            _icon.Icon = System.Drawing.SystemIcons.Application;
            _icon.Text = "BadWolfTeamCity";
            _icon.ContextMenuStrip = _menu;
            _icon.MouseDoubleClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left) dispatcher.BeginInvoke(open);
            };
        }
        catch
        {
            _icon.Dispose();
            _menu.Dispose();
            throw;
        }
    }

    internal void ShowIcon() => _icon.Visible = true;
    internal void HideIcon() => _icon.Visible = false;

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}
