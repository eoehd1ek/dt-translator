using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using DeadlyTrickTranslator.Core;
using PixelRect = System.Drawing.Rectangle;

namespace DeadlyTrickTranslator.UI;

internal sealed class OverlayWindow : Window
{
    private static readonly FontFamily OverlayFontFamily = new("Malgun Gothic, Segoe UI");
    private static readonly Brush MessageBackground = Freeze(new SolidColorBrush(Color.FromArgb(218, 14, 20, 30)));
    private static readonly Brush MessageBorder = Freeze(new SolidColorBrush(Color.FromArgb(85, 148, 197, 255)));
    private static readonly Brush MessageForeground = Freeze(new SolidColorBrush(Color.FromRgb(245, 249, 255)));
    private static readonly Brush SpeakerForeground = Freeze(new SolidColorBrush(Color.FromRgb(147, 213, 255)));

    private static readonly Brush BadgeBackground = Freeze(new SolidColorBrush(Color.FromArgb(200, 14, 20, 30)));
    private static readonly Brush BadgeActiveBorder = Freeze(new SolidColorBrush(Color.FromArgb(95, 100, 180, 255)));
    private static readonly Brush BadgePausedBorder = Freeze(new SolidColorBrush(Color.FromArgb(100, 248, 113, 113)));
    private static readonly Brush BadgeWarningBorder = Freeze(new SolidColorBrush(Color.FromArgb(100, 251, 191, 36)));

    private static readonly Brush ActiveDotBrush = Freeze(new SolidColorBrush(Color.FromRgb(74, 222, 128)));
    private static readonly Brush PausedDotBrush = Freeze(new SolidColorBrush(Color.FromRgb(248, 113, 113)));
    private static readonly Brush WarningDotBrush = Freeze(new SolidColorBrush(Color.FromRgb(251, 191, 36)));
    private static readonly Brush BadgeActiveText = Freeze(new SolidColorBrush(Color.FromRgb(235, 244, 255)));
    private static readonly Brush BadgePausedText = Freeze(new SolidColorBrush(Color.FromRgb(254, 202, 202)));

    private readonly Canvas _blocksCanvas = new()
    {
        Background = Brushes.Transparent,
        ClipToBounds = true,
        IsHitTestVisible = false
    };
    private readonly Ellipse _statusDot = new()
    {
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly TextBlock _statusText = new()
    {
        FontFamily = OverlayFontFamily,
        FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border _statusBadge;
    private readonly Action<string> _log;

    private PixelRect _position;
    private RenderSnapshot? _lastRender;

    private sealed record RenderSnapshot(
        PixelRect Viewport,
        double DpiScale,
        TranslationLanguage Source,
        TranslationLanguage Target,
        double FontSize,
        bool Paused,
        bool ServerConfigured,
        bool ServerUnavailable,
        OverlayBlock[] Blocks);

    public OverlayWindow(Action<string> log)
    {
        _log = log;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Width = 300;
        Height = 200;

        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        SourceInitialized += (_, _) => WindowInterop.ConfigureTransparentOverlay(new WindowInteropHelper(this).Handle, _log);

        var badgeContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        badgeContent.Children.Add(_statusDot);
        badgeContent.Children.Add(_statusText);

        _statusBadge = new Border
        {
            Child = badgeContent,
            Background = BadgeBackground,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false
        };

        var root = new Grid
        {
            Background = Brushes.Transparent,
            ClipToBounds = true,
            IsHitTestVisible = false
        };
        root.Children.Add(_blocksCanvas);
        root.Children.Add(_statusBadge);
        Content = root;
    }

    public void Render(OverlayFrame? frame, UserPreferences preferences)
    {
        if (frame is null || frame.Viewport.Width < 160 || frame.Viewport.Height < 90)
        {
            if (IsVisible)
                Hide();
            _lastRender = null;
            return;
        }

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (!IsVisible || _position != frame.Viewport)
        {
            if (!WindowInterop.Position(hwnd, frame.Viewport, topmost: true))
            {
                Hide();
                _lastRender = null;
                return;
            }
            if (!IsVisible)
            {
                Show();
                WindowInterop.Position(hwnd, frame.Viewport, topmost: true);
            }
            _position = frame.Viewport;
        }

        double dpiScale = Math.Max(WindowInterop.GetDpiForWindow(hwnd), 96u) / 96.0;
        if (IsSameRender(_lastRender, frame, preferences, dpiScale))
            return;

        double canvasWidth = frame.Viewport.Width / dpiScale;
        double canvasHeight = frame.Viewport.Height / dpiScale;
        if (Math.Abs(Width - canvasWidth) > 0.5)
            Width = canvasWidth;
        if (Math.Abs(Height - canvasHeight) > 0.5)
            Height = canvasHeight;
        WindowInterop.Position(hwnd, frame.Viewport, topmost: true);
        double scale = canvasHeight / 1080.0;

        UpdateStatusBadge(frame, preferences, canvasWidth, canvasHeight, scale);
        RenderBlocks(frame, preferences, canvasWidth, canvasHeight, scale);

        _lastRender = new RenderSnapshot(
            frame.Viewport,
            dpiScale,
            preferences.Source,
            preferences.Target,
            preferences.OverlayFontSize,
            frame.Paused,
            frame.ServerConfigured,
            frame.ServerUnavailable,
            frame.Blocks);
    }

    private void UpdateStatusBadge(OverlayFrame frame, UserPreferences preferences,
        double canvasWidth, double canvasHeight, double scale)
    {
        string pair = $"{preferences.Source.GetBadgeCode()} -> {preferences.Target.GetBadgeCode()}";
        if (frame.Paused)
        {
            _statusText.Text = $"{pair} (STOP)";
            _statusText.Foreground = BadgePausedText;
            _statusDot.Fill = PausedDotBrush;
            _statusBadge.BorderBrush = BadgePausedBorder;
            _statusBadge.Opacity = 0.80;
        }
        else if (!frame.ServerConfigured || frame.ServerUnavailable)
        {
            _statusText.Text = $"{pair} ({(frame.ServerConfigured ? "SERVER UNREACHABLE" : "NO SERVER")})";
            _statusText.Foreground = BadgeActiveText;
            _statusDot.Fill = WarningDotBrush;
            _statusBadge.BorderBrush = BadgeWarningBorder;
            _statusBadge.Opacity = 0.90;
        }
        else
        {
            _statusText.Text = pair;
            _statusText.Foreground = BadgeActiveText;
            _statusDot.Fill = ActiveDotBrush;
            _statusBadge.BorderBrush = BadgeActiveBorder;
            _statusBadge.Opacity = 0.92;
        }

        double fontSize = Math.Max(10.5, 13.0 * scale);
        double dotSize = Math.Max(6.0, 7.5 * scale);
        _statusText.FontSize = fontSize;
        _statusDot.Width = dotSize;
        _statusDot.Height = dotSize;
        _statusDot.Margin = new Thickness(0, 0, Math.Max(5.0, 6.0 * scale), 0);

        double padX = Math.Max(7.0, 9.0 * scale);
        double padY = Math.Max(2.5, 3.5 * scale);
        _statusBadge.Padding = new Thickness(padX, padY, padX, padY);
        _statusBadge.CornerRadius = new CornerRadius(Math.Max(4.0, 6.0 * scale));
        _statusBadge.Margin = new Thickness(0, Math.Max(4.0, canvasHeight * 0.008), Math.Max(8.0, canvasWidth * 0.010), 0);
    }

    private void RenderBlocks(OverlayFrame frame, UserPreferences preferences,
        double canvasWidth, double canvasHeight, double scale)
    {
        _blocksCanvas.Children.Clear();
        if (frame.Paused || frame.Blocks.Length == 0)
            return;

        double messageFontSize = Math.Max(11.0, preferences.OverlayFontSize * scale);
        double speakerFontSize = Math.Max(10.0, messageFontSize * 0.90);
        double msgPadX = Math.Max(5.0, 7.0 * scale);
        double msgPadY = Math.Max(2.0, 2.5 * scale);
        double msgGapY = Math.Max(2.0, canvasHeight * 0.0035);

        foreach (var block in frame.Blocks)
        {
            var translated = block.TranslatedText.Trim();
            if (translated.Length == 0)
                continue;

            double left = Math.Max(4.0, block.Bounds.X * canvasWidth - msgPadX * 0.8);
            double maxWidth = Math.Max(120.0, Math.Min(canvasWidth - left - 12.0, canvasWidth * 0.34));
            double top = Math.Min(
                (block.Bounds.Y + block.Bounds.Height) * canvasHeight + msgGapY,
                Math.Max(4.0, canvasHeight - messageFontSize * 2.0));

            var textBlock = new TextBlock
            {
                FontFamily = OverlayFontFamily,
                FontSize = messageFontSize,
                Foreground = MessageForeground,
                TextWrapping = TextWrapping.Wrap
            };
            if (!string.IsNullOrWhiteSpace(block.SpeakerText))
            {
                textBlock.Inlines.Add(new Run($"[{block.SpeakerText}] ")
                {
                    FontSize = speakerFontSize,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = SpeakerForeground
                });
            }
            textBlock.Inlines.Add(new Run(translated));

            var card = new Border
            {
                Background = MessageBackground,
                BorderBrush = MessageBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(Math.Max(4.0, 6.0 * scale)),
                Padding = new Thickness(msgPadX, msgPadY, msgPadX, msgPadY + 0.5),
                MaxWidth = maxWidth,
                Child = textBlock
            };
            Canvas.SetLeft(card, left);
            Canvas.SetTop(card, top);
            _blocksCanvas.Children.Add(card);
        }
    }

    private static bool IsSameRender(RenderSnapshot? previous, OverlayFrame frame, UserPreferences preferences, double dpiScale) =>
        previous is not null
        && previous.Viewport == frame.Viewport
        && Math.Abs(previous.DpiScale - dpiScale) < 0.001
        && previous.Source == preferences.Source
        && previous.Target == preferences.Target
        && previous.FontSize == preferences.OverlayFontSize
        && previous.Paused == frame.Paused
        && previous.ServerConfigured == frame.ServerConfigured
        && previous.ServerUnavailable == frame.ServerUnavailable
        && previous.Blocks.SequenceEqual(frame.Blocks);

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
