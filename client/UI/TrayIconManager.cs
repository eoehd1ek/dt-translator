using System.Drawing;
using DeadlyTrickTranslator.Core;
using Forms = System.Windows.Forms;

namespace DeadlyTrickTranslator.UI;

internal sealed class TrayIconManager : IDisposable
{
    private readonly Icon _icon;
    private readonly Forms.NotifyIcon _tray;
    private readonly Forms.ContextMenuStrip _menu = new();
    private readonly Forms.ToolStripMenuItem _chinese = new("Chinese room (CN <-> KO)");
    private readonly Forms.ToolStripMenuItem _japanese = new("Japanese room (JP <-> KO)");
    private readonly Forms.ToolStripMenuItem _pause = new("Pause translation");
    private readonly Forms.ToolStripMenuItem[] _fontItems;

    public TrayIconManager(Action<RoomMode> changeRoom, Action togglePause, Action<double> changeFont, Action exit)
    {
        _icon = (Icon)SystemIcons.Application.Clone();
        _chinese.Click += (_, _) => changeRoom(RoomMode.Chinese);
        _japanese.Click += (_, _) => changeRoom(RoomMode.Japanese);
        _pause.Click += (_, _) => togglePause();

        var font = new Forms.ToolStripMenuItem("Overlay text size");
        _fontItems = [MakeFontItem("Small", 13), MakeFontItem("Medium", 16), MakeFontItem("Large", 21)];
        font.DropDownItems.AddRange(_fontItems);
        _menu.Items.AddRange([_chinese, _japanese, font, _pause, new Forms.ToolStripSeparator(),
            new Forms.ToolStripMenuItem("Exit", null, (_, _) => exit())]);

        _tray = new Forms.NotifyIcon
        {
            Icon = _icon, Text = "Deadly Trick Translator", ContextMenuStrip = _menu, Visible = true
        };

        Forms.ToolStripMenuItem MakeFontItem(string label, double size) =>
            new(label, null, (_, _) => changeFont(size)) { Tag = size };
    }

    public void Update(UserPreferences preferences, bool paused)
    {
        _chinese.Checked = preferences.Room == RoomMode.Chinese;
        _japanese.Checked = preferences.Room == RoomMode.Japanese;
        _pause.Checked = paused;
        _pause.Text = paused ? "Resume translation" : "Pause translation";
        foreach (var item in _fontItems)
            item.Checked = item.Tag is double size && size == preferences.OverlayFontSize;
    }

    public void Notify(string message, bool warning = false) => _tray.ShowBalloonTip(3_000, "Deadly Trick Translator", message,
        warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        _tray.Visible = false;
        _tray.Dispose();
        _menu.Dispose();
        _icon.Dispose();
    }
}
