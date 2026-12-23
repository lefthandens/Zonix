using System.Drawing;
using System.Windows;
using System.Windows.Forms;
using Zonix.ViewModels;

namespace Zonix.Views;

/// <summary>The icon next to the clock, with a menu for the things you need quickly.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly ContextMenuStrip _menu = new();
    private readonly MainViewModel _main;
    private readonly Action _open;
    private readonly Action _exit;

    public TrayIcon(MainViewModel main, Action open, Action exit)
    {
        _main = main;
        _open = open;
        _exit = exit;

        using var picture = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Zonix;component/Assets/Zonix.ico")).Stream;
        _icon = new NotifyIcon
        {
            Icon = new Icon(picture, SystemInformation.SmallIconSize),
            ContextMenuStrip = _menu,
            Text = "Zonix",
            Visible = true,
        };
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                _open();
        };
        _icon.BalloonTipClicked += (_, _) => _open();

        FillMenu();
        _menu.Opening += (_, _) => FillMenu();
    }

    public void ShowMessage(string title, string text) => _icon.ShowBalloonTip(5000, title, text, ToolTipIcon.None);

    public void Dispose()
    {
        _icon.Visible = false; // Otherwise the icon stays until you move the mouse over it.
        _icon.Dispose();
        _menu.Dispose();
    }

    private void FillMenu()
    {
        _menu.Items.Clear();
        _menu.Items.Add(new ToolStripMenuItem("Open Zonix", null, (_, _) => _open()) { Font = new Font(_menu.Font, System.Drawing.FontStyle.Bold) });
        _menu.Items.Add(new ToolStripSeparator());
        foreach (var button in _main.Profiles.Buttons)
        {
            // "&&" shows one "&". A single one would underline the next letter.
            _menu.Items.Add(new ToolStripMenuItem(button.Name.Replace("&", "&&"), null, (_, _) => button.IsActive = true)
            {
                Checked = button.IsActive,
            });
        }

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(new ToolStripMenuItem(_main.MuteText, null, (_, _) => _main.ToggleMuteCommand.Execute(null)));
        _menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => _exit()));
    }
}
