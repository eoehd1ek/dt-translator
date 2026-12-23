using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DeadlyTrickTranslator.Core;
using DeadlyTrickTranslator.Translation;
using PixelRect = System.Drawing.Rectangle;

namespace DeadlyTrickTranslator.UI;

internal sealed class InputPopupWindow : Window
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly TextBox _input = new()
    {
        FontSize = 17, Padding = new Thickness(8, 5, 8, 5), AcceptsReturn = false
    };
    private readonly TextBlock _status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly Func<string, CancellationToken, Task<string>> _translate;
    private readonly Action<string> _copy;
    private readonly Action<string> _log;
    private bool _busy;
    private bool _closed;

    public InputPopupWindow(TranslationLanguage roomLanguage, TranslationLanguage userLanguage,
        Func<string, CancellationToken, Task<string>> translate, Action<string> copy, Action<string> log)
    {
        _translate = translate;
        _copy = copy;
        _log = log;
        Title = "Deadly Trick Translator";
        Width = 430;
        Height = 162;
        WindowStyle = WindowStyle.ToolWindow;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = Brushes.WhiteSmoke;

        var panel = new StackPanel { Margin = new Thickness(14, 10, 14, 10) };
        panel.Children.Add(new TextBlock
        {
            Text = $"{userLanguage.GetDisplayName()} -> {roomLanguage.GetDisplayName()}",
            FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6)
        });
        panel.Children.Add(_input);
        panel.Children.Add(_status);
        SetStatus("Enter translates and copies. Esc cancels.");
        Content = panel;
        Loaded += (_, _) => _input.Focus();
        PreviewKeyDown += OnPreviewKeyDown;
    }

    public void Open(ActiveGame game)
    {
        var interop = new WindowInteropHelper(this) { Owner = game.Window.Handle };
        var hwnd = interop.EnsureHandle();
        double scale = Math.Max(WindowInterop.GetDpiForWindow(game.Window.Handle), 96u) / 96d;
        var workArea = System.Windows.Forms.Screen.FromHandle(game.Window.Handle).WorkingArea;
        int width = Math.Min((int)Math.Round(Width * scale), workArea.Width);
        int height = Math.Min((int)Math.Round(Height * scale), workArea.Height);
        var gameBounds = game.ClientBounds;
        var placement = new PixelRect(
            Math.Clamp(gameBounds.Left + (gameBounds.Width - width) / 2, workArea.Left, workArea.Right - width),
            Math.Clamp(gameBounds.Top + (gameBounds.Height - height) / 2, workArea.Top, workArea.Bottom - height), width, height);
        WindowInterop.Position(hwnd, placement);
        Show();
        WindowInterop.Position(hwnd, placement);
        Activate();
        _input.Focus();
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
        SetStatus("Translating...");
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
                SetStatus(ex switch
                {
                    ExternalException => "Clipboard is busy. Press Enter to try again.",
                    ProxyApiException { Retryable: false } => ex.Message,
                    ProxyApiException => "Translation failed. Press Enter to try again.",
                    _ => ex.Message
                }, error: true);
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
                _input.Focus();
            }
        }
    }

    private void SetStatus(string text, bool error = false)
    {
        _status.Foreground = error ? Brushes.Firebrick : Brushes.DimGray;
        _status.Text = text;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _cancel.Cancel();
        if (!_busy)
            _cancel.Dispose();
        base.OnClosed(e);
    }
}
