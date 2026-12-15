using Noctera.Core.Localization;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Noctera.App.Platform;

/// <summary>The icon by the clock: open Noctera, switch work modes, or quit.</summary>
internal sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ToolStripMenuItem _workModes;

    public Tray(Action open, Func<bool> workModesOn, Action<bool> setWorkModes, Action quit)
    {
        var menu = new Forms.ContextMenuStrip();
        var openItem = menu.Items.Add("Open Noctera", null, (_, _) => open());
        _workModes = new Forms.ToolStripMenuItem("Work modes") { CheckOnClick = true };
        _workModes.Click += (_, _) => setWorkModes(_workModes.Checked);
        menu.Items.Add(_workModes);
        menu.Items.Add(new Forms.ToolStripSeparator());
        var quitItem = menu.Items.Add("Quit Noctera", null, (_, _) => quit());
        menu.Opening += (_, _) =>
        {
            _workModes.Checked = workModesOn();
            openItem.Text = Translator.T("Open Noctera");
            _workModes.Text = Translator.T("Work modes");
            quitItem.Text = Translator.T("Quit Noctera");
        };

        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Noctera.ico"))!.Stream;
        _icon = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize),
            Text = "Afina by Noctera",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
        _icon.BalloonTipClicked += (_, _) => (_onClick ?? open)();
        _icon.BalloonTipClosed += (_, _) => _onClick = null;
    }

    private Action? _onClick;

    /// <param name="onClick">What clicking the note does; opens Noctera when not given.</param>
    public void Note(string title, string text, Action? onClick = null)
    {
        _onClick = onClick;
        _icon.ShowBalloonTip(5000, Translator.T(title), Translator.T(text), Forms.ToolTipIcon.None);
    }

    /// <summary>The words over the icon, such as "Afina by Noctera · Grade B". At most 63 characters.</summary>
    public void SetText(string text) => _icon.Text = text.Length > 63 ? text[..63] : text;

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
