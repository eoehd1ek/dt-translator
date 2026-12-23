using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using DeadlyTrickTranslator.Core;
using PixelRect = System.Drawing.Rectangle;

namespace DeadlyTrickTranslator.UI;

internal sealed class OverlayWindow : Window
{
    private readonly TextBlock _header = new() { FontSize = 11, FontWeight = FontWeights.Bold, Foreground = Brushes.LightSkyBlue };
    private readonly TextBlock _text = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.White, Margin = new Thickness(0, 5, 0, 0) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
    private PixelRect _position;

    public OverlayWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowActivated = false;
        ShowInTaskbar = false;
        Focusable = false;
        IsHitTestVisible = false;
        Width = 300;
        Height = 130;
        SourceInitialized += (_, _) => WindowInterop.MakeClickThrough(new WindowInteropHelper(this).Handle);

        var content = new DockPanel();
        DockPanel.SetDock(_header, Dock.Top);
        content.Children.Add(_header);
        _scroll.Content = _text;
        _scroll.ScrollChanged += (_, e) =>
        {
            if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0)
                _scroll.ScrollToBottom();
        };
        content.Children.Add(_scroll);
        Content = new Border
        {
            Child = content, Padding = new Thickness(12, 8, 12, 10), CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(210, 13, 24, 35)),
            ClipToBounds = true, VerticalAlignment = VerticalAlignment.Bottom
        };
    }

    public void Render(OverlayFrame? frame, UserPreferences preferences)
    {
        if (frame is null || GetPlacement(frame.Viewport, frame.ChatRegion) is not { } placement)
        {
            if (IsVisible)
                Hide();
            return;
        }

        _header.Text = preferences.Room == RoomMode.Japanese ? "DT / JP > KO" : "DT / CN > KO";
        _text.FontSize = preferences.OverlayFontSize;
        var text = frame.Translations.Length > 0 ? string.Join("\n", frame.Translations)
            : frame.ServerConfigured ? "Waiting for translated chat..." : "Translation server is not configured.";
        if (_text.Text != text)
        {
            _text.Text = text;
            _scroll.ScrollToBottom();
        }

        if (!IsVisible || _position != placement)
        {
            var hwnd = new WindowInteropHelper(this).EnsureHandle();
            if (!WindowInterop.Position(hwnd, placement))
            {
                Hide();
                return;
            }
            if (!IsVisible)
            {
                Show();
                WindowInterop.Position(hwnd, placement);
            }
            _position = placement;
        }
    }

    internal static PixelRect? GetPlacement(PixelRect viewport, PixelRect chat)
    {
        // Leave room for desktop capture even when the user moves the normalized ROI.
        int gap = Math.Max(4, viewport.Width / 160);
        int width = Math.Max(1, viewport.Width * 3 / 10);
        int height = Math.Min(viewport.Height - 2 * gap, Math.Max(viewport.Height / 6, chat.Height));
        if (height < 50 || width < 80)
            return null;

        int top = Math.Clamp(chat.Bottom - height, viewport.Top + gap, viewport.Bottom - gap - height);
        foreach (var side in new[] { (Left: chat.Right + gap, Right: viewport.Right - gap),
                     (Left: viewport.Left + gap, Right: chat.Left - gap) })
        {
            int available = side.Right - side.Left;
            if (available >= viewport.Width / 5)
                return new PixelRect(side.Left, top, Math.Min(width, available), height);
        }

        int left = Math.Clamp(chat.Left, viewport.Left, viewport.Right - width);
        int above = chat.Top - viewport.Top - 2 * gap;
        if (above >= 50)
            return new PixelRect(left, chat.Top - gap - Math.Min(height, above), width, Math.Min(height, above));
        int below = viewport.Bottom - chat.Bottom - 2 * gap;
        return below >= 50 ? new PixelRect(left, chat.Bottom + gap, width, Math.Min(height, below)) : null;
    }
}
