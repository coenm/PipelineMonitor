namespace PipelineMonitor.Desktop;

using System;
using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

public sealed class TrayIconService : IDisposable
{
    private readonly Forms.NotifyIcon _tray;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Icon _icon;

    public TrayIconService(MainWindow window)
    {
        using var stream = Application.GetResourceStream(
            new Uri("pack://application:,,,/PipelineMonitor.Desktop;component/Assets/PipelineMonitor.ico")).Stream;
        using var source = new Icon(stream, 32, 32);
        _icon = (Icon)source.Clone();
        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("Show monitor", null, (_, _) => window.ShowAndActivate());
        _menu.Items.Add("Hide monitor", null, (_, _) => window.Hide());
        _menu.Items.Add("Preferences", null, (_, _) => window.OpenPreferences());
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Exit Pipeline Monitor", null, (_, _) => window.ExitApplication());
        _tray = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = "Pipeline Monitor",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                window.ShowAndActivate();
            }
        };
    }

    public void Dispose()
    {
        _tray.Visible = false;
        _tray.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }
}
