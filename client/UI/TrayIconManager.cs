using System.Drawing;
using System.Reflection;
using DeadlyTrickTranslator.Core;
using Forms = System.Windows.Forms;

namespace DeadlyTrickTranslator.UI;

internal sealed class TrayIconManager : IDisposable
{
    private readonly Icon _icon;
    private readonly Font _headerFont;
    private readonly string _versionLabel;
    private readonly Forms.NotifyIcon _tray;
    private readonly Forms.ContextMenuStrip _menu = new();
    private readonly Dictionary<TranslationLanguage, Forms.ToolStripMenuItem> _sourceItems = new();
    private readonly Dictionary<TranslationLanguage, Forms.ToolStripMenuItem> _targetItems = new();
    private readonly Forms.ToolStripMenuItem _pause = new("Pause translation")
    {
        ShortcutKeyDisplayString = GameHotKey.TogglePauseDisplayName
    };
    private readonly Forms.ToolStripMenuItem[] _fontItems;

    public TrayIconManager(
        Action<TranslationLanguage> changeSource,
        Action<TranslationLanguage> changeTarget,
        Action togglePause,
        Action<double> changeFont,
        Action exit)
    {
        _icon = LoadAppIcon();
        _headerFont = new Font(_menu.Font, FontStyle.Bold);
        _versionLabel = LoadVersionLabel();
        _pause.Click += (_, _) => togglePause();

        _menu.Items.Add(MakeHeader($"Deadly Trick Translator ({_versionLabel})"));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(MakeHeader("Source (Room)"));
        foreach (var language in TranslationLanguages.All)
        {
            var item = new Forms.ToolStripMenuItem(language.GetDisplayName(), null, (_, _) => changeSource(language));
            _sourceItems[language] = item;
            _menu.Items.Add(item);
        }

        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add(MakeHeader("Target (Me)"));
        foreach (var language in TranslationLanguages.All)
        {
            var item = new Forms.ToolStripMenuItem(language.GetDisplayName(), null, (_, _) => changeTarget(language));
            _targetItems[language] = item;
            _menu.Items.Add(item);
        }

        _menu.Items.Add(new Forms.ToolStripSeparator());
        var font = new Forms.ToolStripMenuItem("Overlay text size");
        _fontItems = [MakeFontItem("Small", 13), MakeFontItem("Medium", 16), MakeFontItem("Large", 21)];
        font.DropDownItems.AddRange(_fontItems);
        _menu.Items.AddRange([font, _pause, new Forms.ToolStripSeparator(),
            new Forms.ToolStripMenuItem("Exit", null, (_, _) => exit())]);

        _tray = new Forms.NotifyIcon
        {
            Icon = _icon,
            Text = "Deadly Trick Translator",
            ContextMenuStrip = _menu,
            Visible = true
        };

        Forms.ToolStripMenuItem MakeHeader(string label) =>
            new(label) { Enabled = false, Font = _headerFont };

        Forms.ToolStripMenuItem MakeFontItem(string label, double size) =>
            new(label, null, (_, _) => changeFont(size)) { Tag = size };
    }

    public void Update(UserPreferences preferences, bool paused)
    {
        foreach (var (language, item) in _sourceItems)
            item.Checked = language == preferences.Source;
        foreach (var (language, item) in _targetItems)
            item.Checked = language == preferences.Target;

        _pause.Checked = paused;
        _pause.Text = paused ? "Resume translation" : "Pause translation";
        foreach (var item in _fontItems)
            item.Checked = item.Tag is double size && size == preferences.OverlayFontSize;

        string pair = $"{preferences.Source.GetBadgeCode()} -> {preferences.Target.GetBadgeCode()}";
        _tray.Text = paused
            ? $"Deadly Trick Translator ({pair} STOP)"
            : $"Deadly Trick Translator ({pair})";
    }

    public void Notify(string message, bool warning = false) => _tray.ShowBalloonTip(3_000,
        $"Deadly Trick Translator {_versionLabel}", message,
        warning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        _tray.Visible = false;
        _tray.Dispose();
        _menu.Dispose();
        _headerFont.Dispose();
        _icon.Dispose();
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            var resource = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            if (resource is not null)
            {
                using var stream = resource.Stream;
                return new Icon(stream, Forms.SystemInformation.SmallIconSize);
            }
        }
        catch (Exception)
        {
            // Fall through to executable icon or default system icon.
        }

        if (Environment.ProcessPath is { Length: > 0 } exePath
            && Icon.ExtractAssociatedIcon(exePath) is { } exeIcon)
        {
            return exeIcon;
        }

        return (Icon)SystemIcons.Application.Clone();
    }

    private static string LoadVersionLabel()
    {
        var raw = typeof(TrayIconManager).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(raw))
            return "dev";
        int plus = raw.IndexOf('+');
        var cleaned = (plus >= 0 ? raw[..plus] : raw).Trim();
        if (cleaned.Length == 0)
            return "dev";
        return char.IsAsciiDigit(cleaned[0]) ? $"v{cleaned}" : cleaned;
    }
}
