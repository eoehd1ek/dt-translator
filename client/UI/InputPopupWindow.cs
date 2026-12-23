using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using DeadlyTrickTranslator.Capture;
using DeadlyTrickTranslator.Core;
using DeadlyTrickTranslator.Translation;
using PixelRect = System.Drawing.Rectangle;

namespace DeadlyTrickTranslator.UI;

internal sealed class InputPopupWindow : Window
{
    private const double CardWidth = 520;
    private const double ShadowMargin = 16;
    private const string DefaultHint = "Enter Translate · Esc";

    private static readonly FontFamily PopupFontFamily = new("Malgun Gothic, Segoe UI");
    private static readonly Brush CardBackground = Freeze(new SolidColorBrush(Color.FromArgb(242, 22, 22, 25)));
    private static readonly Brush CardBorder = Freeze(new SolidColorBrush(Color.FromRgb(58, 58, 64)));
    private static readonly Brush PrimaryText = Freeze(new SolidColorBrush(Color.FromRgb(244, 244, 246)));
    private static readonly Brush SecondaryText = Freeze(new SolidColorBrush(Color.FromRgb(161, 161, 170)));
    private static readonly Brush MutedText = Freeze(new SolidColorBrush(Color.FromRgb(113, 113, 122)));
    private static readonly Brush PlaceholderText = Freeze(new SolidColorBrush(Color.FromRgb(82, 82, 91)));
    private static readonly Brush SelectionHighlight = Freeze(new SolidColorBrush(Color.FromRgb(82, 82, 91)));
    private static readonly Brush ErrorText = Freeze(new SolidColorBrush(Color.FromRgb(248, 113, 113)));

    private readonly CancellationTokenSource _cancel = new();
    private readonly Border _card;
    private readonly TextBox _input;
    private readonly TextBlock _placeholder;
    private readonly TextBlock _hint;
    private readonly TextBlock _error;
    private readonly TranslateTransform _slideTransform = new(0, 5);
    private readonly Func<string, CancellationToken, Task<string>> _translate;
    private readonly Action<string> _copy;
    private readonly Action<string> _log;

    private PixelRect _anchorViewport;
    private PixelRect _anchorWorkArea;
    private double _dpiScale = 1.0;
    private bool _hasAnchor;
    private bool _userDragged;
    private bool _busy;
    private bool _closed;

    public InputPopupWindow(TranslationLanguage roomLanguage, TranslationLanguage userLanguage,
        Func<string, CancellationToken, Task<string>> translate, Action<string> copy, Action<string> log)
    {
        _translate = translate;
        _copy = copy;
        _log = log;

        Title = "Deadly Trick Translator";
        Width = CardWidth + ShadowMargin * 2;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;

        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var languageLabel = new TextBlock
        {
            Text = $"{userLanguage.GetBadgeCode()} → {roomLanguage.GetBadgeCode()}",
            FontFamily = PopupFontFamily,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = SecondaryText,
            VerticalAlignment = VerticalAlignment.Center
        };

        _hint = new TextBlock
        {
            Text = DefaultHint,
            FontFamily = PopupFontFamily,
            FontSize = 11.5,
            Foreground = MutedText,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };

        var header = new Grid { Margin = new Thickness(0, 0, 0, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(languageLabel, 0);
        Grid.SetColumn(_hint, 1);
        header.Children.Add(languageLabel);
        header.Children.Add(_hint);

        _error = new TextBlock
        {
            FontFamily = PopupFontFamily,
            FontSize = 12,
            Foreground = ErrorText,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 0),
            Visibility = Visibility.Collapsed
        };

        _placeholder = new TextBlock
        {
            Text = "Type a message...",
            FontFamily = PopupFontFamily,
            FontSize = 17,
            Foreground = PlaceholderText,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };

        _input = new TextBox
        {
            FontFamily = PopupFontFamily,
            FontSize = 17,
            Foreground = PrimaryText,
            CaretBrush = PrimaryText,
            SelectionBrush = SelectionHighlight,
            SelectionOpacity = 0.65,
            Background = Brushes.Transparent,
            BorderBrush = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            VerticalContentAlignment = VerticalAlignment.Center,
            AcceptsReturn = false,
            FocusVisualStyle = null,
            Template = CreateBorderlessTextBoxTemplate()
        };
        _input.TextChanged += (_, _) =>
        {
            UpdatePlaceholderVisibility();
            if (!_busy && _error.Visibility == Visibility.Visible)
                ClearError();
        };
        _input.LostKeyboardFocus += (_, _) => UpdatePlaceholderVisibility();
        TextCompositionManager.AddPreviewTextInputStartHandler(_input, (_, _) => _placeholder.Visibility = Visibility.Collapsed);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(_input, (_, e) =>
            _placeholder.Visibility = string.IsNullOrEmpty(_input.Text) && string.IsNullOrEmpty(e.TextComposition.CompositionText)
                ? Visibility.Visible
                : Visibility.Collapsed);
        TextCompositionManager.AddTextInputHandler(_input, (_, _) => UpdatePlaceholderVisibility());

        var inputHost = new Grid { MinHeight = 28 };
        inputHost.Children.Add(_placeholder);
        inputHost.Children.Add(_input);

        var stack = new StackPanel();
        stack.Children.Add(header);
        stack.Children.Add(inputHost);
        stack.Children.Add(_error);

        _card = new Border
        {
            Margin = new Thickness(ShadowMargin),
            Padding = new Thickness(20, 14, 20, 16),
            Background = CardBackground,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Child = stack,
            RenderTransform = _slideTransform,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 18,
                ShadowDepth = 4,
                Direction = 270,
                Opacity = 0.45
            }
        };
        _card.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && !_input.IsMouseOver)
            {
                _userDragged = true;
                try
                {
                    DragMove();
                }
                catch (InvalidOperationException)
                {
                    // Ignore if mouse button was released before DragMove started.
                }
                _input.Focus();
            }
        };

        Content = _card;

        SourceInitialized += (_, _) => WindowInterop.ExcludeFromCapture(new WindowInteropHelper(this).Handle, _log);
        Loaded += (_, _) =>
        {
            if (_hasAnchor && !_userDragged)
                ApplyAnchoredPosition(new WindowInteropHelper(this).Handle);
            PlayOpenAnimation();
            _input.Focus();
        };
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public void Open(ActiveGame game)
    {
        var interop = new WindowInteropHelper(this) { Owner = game.Window.Handle };
        var hwnd = interop.EnsureHandle();
        _dpiScale = Math.Max(WindowInterop.GetDpiForWindow(game.Window.Handle), 96u) / 96d;
        _anchorWorkArea = System.Windows.Forms.Screen.FromHandle(game.Window.Handle).WorkingArea;

        var viewport = ViewportGeometry.Centered16By9(game.ClientBounds);
        _anchorViewport = viewport is { Width: > 0, Height: > 0 } ? viewport : game.ClientBounds;
        _hasAnchor = true;

        Opacity = 0;
        ApplyAnchoredPosition(hwnd);
        Show();
        ApplyAnchoredPosition(hwnd);
        WindowInterop.BringToForeground(hwnd);
        Activate();
        _input.Focus();
        Keyboard.Focus(_input);
    }

    public void FocusInput()
    {
        if (_closed)
            return;

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0)
            WindowInterop.BringToForeground(hwnd);
        Activate();
        _input.Focus();
        Keyboard.Focus(_input);
    }

    private double MeasureCardHeight()
    {
        _card.Measure(new Size(Width, double.PositiveInfinity));
        double measured = Math.Ceiling(_card.DesiredSize.Height);
        return measured > 1 ? measured : 114;
    }

    private void ApplyAnchoredPosition(nint hwnd)
    {
        double logicalHeight = MeasureCardHeight();
        Height = logicalHeight;

        int width = Math.Min((int)Math.Round(Width * _dpiScale), _anchorWorkArea.Width);
        int height = Math.Min((int)Math.Round(logicalHeight * _dpiScale), _anchorWorkArea.Height);
        int shadowPx = (int)Math.Round(ShadowMargin * _dpiScale);
        int visibleBottomMargin = Math.Clamp(
            (int)Math.Round(_anchorViewport.Height * 0.06),
            (int)Math.Round(24 * _dpiScale),
            (int)Math.Round(84 * _dpiScale));

        int desiredX = _anchorViewport.Left + (_anchorViewport.Width - width) / 2;
        int desiredY = _anchorViewport.Bottom - height - visibleBottomMargin + shadowPx;

        var placement = new PixelRect(
            Math.Clamp(desiredX, _anchorWorkArea.Left, _anchorWorkArea.Right - width),
            Math.Clamp(desiredY, _anchorWorkArea.Top, _anchorWorkArea.Bottom - height),
            width,
            height);

        WindowInterop.Position(hwnd, placement, topmost: true);
    }

    private void RefreshHeightForContent()
    {
        if (!_hasAnchor)
            return;
        if (_userDragged)
        {
            Height = MeasureCardHeight();
            return;
        }
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0)
            ApplyAnchoredPosition(hwnd);
    }

    private void PlayOpenAnimation()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = TimeSpan.FromMilliseconds(95);

        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { EasingFunction = ease });
        _slideTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(5, 0, duration) { EasingFunction = ease });
    }

    private async void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // IME composition uses ImeProcessed instead of a normal Enter/Esc key event.
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == Key.Enter && e.KeyboardDevice.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            if (!_busy && !e.IsRepeat)
                await SubmitAsync();
        }
    }

    private async Task SubmitAsync()
    {
        _busy = true;
        _input.IsReadOnly = true;
        ClearError();
        SetHint("Translating...", active: true);
        var token = _cancel.Token;
        try
        {
            var text = await _translate(_input.Text, token);
            token.ThrowIfCancellationRequested();
            _copy(text);
            Close();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is ProxyApiException or ArgumentException or ExternalException)
        {
            if (!_closed)
            {
                _log($"Input not copied: {ex.Message}");
                ShowError(ex switch
                {
                    ExternalException => "Clipboard is busy. Press Enter to retry.",
                    ProxyApiException { Retryable: false } => ex.Message,
                    ProxyApiException => "Translation failed. Press Enter to retry.",
                    _ => ex.Message
                });
            }
        }
        finally
        {
            _busy = false;
            if (_closed)
                _cancel.Dispose();
            else
            {
                _input.IsReadOnly = false;
                if (_error.Visibility != Visibility.Visible)
                    SetHint(DefaultHint, active: false);
                _input.Focus();
            }
        }
    }

    private void UpdatePlaceholderVisibility() =>
        _placeholder.Visibility = string.IsNullOrEmpty(_input.Text) ? Visibility.Visible : Visibility.Collapsed;

    private void SetHint(string text, bool active)
    {
        _hint.Foreground = active ? SecondaryText : MutedText;
        _hint.Text = text;
    }

    private void ShowError(string message)
    {
        SetHint("Enter Retry · Esc", active: false);
        _error.Text = message;
        _error.Visibility = Visibility.Visible;
        RefreshHeightForContent();
    }

    private void ClearError()
    {
        bool wasVisible = _error.Visibility == Visibility.Visible;
        _error.Text = string.Empty;
        _error.Visibility = Visibility.Collapsed;
        if (!_busy)
            SetHint(DefaultHint, active: false);
        if (wasVisible)
            RefreshHeightForContent();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _cancel.Cancel();
        if (!_busy)
            _cancel.Dispose();
        base.OnClosed(e);
    }

    private static ControlTemplate CreateBorderlessTextBoxTemplate()
    {
        var scrollViewer = new FrameworkElementFactory(typeof(ScrollViewer))
        {
            Name = "PART_ContentHost"
        };
        scrollViewer.SetValue(FocusableProperty, false);
        scrollViewer.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        scrollViewer.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden);
        return new ControlTemplate(typeof(TextBox)) { VisualTree = scrollViewer };
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
