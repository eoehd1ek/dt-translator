using System.Threading;
using System.Windows;
using System.Windows.Threading;
using DeadlyTrickTranslator.Core;
using DeadlyTrickTranslator.Translation;
using DeadlyTrickTranslator.UI;

namespace DeadlyTrickTranslator;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\DeadlyTrickTranslator.SingleInstance";

    private readonly CancellationTokenSource _shutdown = new();
    private readonly List<Task<string>> _pendingInputs = [];
    private Mutex? _instanceMutex;
    private Task? _pipelineTask;
    private ClientPipeline? _pipeline;
    private ProxyApiClient? _proxy;
    private InputTranslator? _inputTranslator;
    private UserPreferencesStore? _preferencesStore;
    private UserPreferences _preferences = new();
    private TrayIconManager? _tray;
    private OverlayWindow? _overlay;
    private GameHotKey? _hotKey;
    private InputPopupWindow? _popup;
    private DispatcherTimer? _uiTimer;
    private bool _paused;
    private bool _exiting;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _instanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            _instanceMutex.Dispose();
            _instanceMutex = null;
            MessageBox.Show(
                "Deadly Trick Translator is already running. Check the system tray.",
                "Deadly Trick Translator",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown(0);
            return;
        }

        try
        {
            var settings = ClientSettings.Load();
            if (settings.EnableConsoleLogging)
                ClientLog.EnableConsole();

            _preferencesStore = new UserPreferencesStore(ClientLog.Write);
            _preferences = _preferencesStore.Load();
            if (!string.IsNullOrWhiteSpace(settings.AppToken))
                _proxy = new ProxyApiClient(settings.ServerUrl, settings.AppToken, ClientLog.Write);
            else
                ClientLog.Write("AppToken is not configured; running local OCR only.");

            var cache = new LruTranslationCache();
            var pipeline = _pipeline = new ClientPipeline(settings, _preferences.Source, _preferences.Target, _proxy, cache, ClientLog.Write);
            _inputTranslator = new InputTranslator(_proxy, cache);
            _overlay = new OverlayWindow(ClientLog.Write);
            _tray = new TrayIconManager(ChangeSource, ChangeTarget, TogglePause, ChangeFont, () => Shutdown());
            _tray.Update(_preferences, _paused);
            _tray.Notify($"In DeadlyTrick: {GameHotKey.InputDisplayName} to type, {GameHotKey.TogglePauseDisplayName} to pause/resume."
                + (_proxy is null ? " Translation server is not configured." : ""));
            _hotKey = new GameHotKey(OpenInput, TogglePause, (key, error) =>
            {
                ClientLog.Write($"{key} registration failed: Win32 error {error}.");
                _tray.Notify($"Could not register {key}. The other shortcuts may still work.", warning: true);
            });

            _pipelineTask = Task.Run(async () =>
            {
                try
                {
                    await pipeline.RunAsync(_shutdown.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    ClientLog.Write($"Client core stopped: {ex.Message}");
                    _ = Dispatcher.InvokeAsync(() => ShowStartupError(ex.Message));
                }
            });
            _uiTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
            _uiTimer.Tick += (_, _) => RefreshUi();
            _uiTimer.Start();
        }
        catch (Exception ex)
        {
            ShowStartupError(ex.Message);
        }
    }

    private void RefreshUi()
    {
        if (_exiting)
            return;
        var game = _pipeline!.GetActiveGame();
        bool gameFocused = game is not null && _popup?.IsActive != true;
        _hotKey!.SetEnabled(inputEnabled: !_paused && gameFocused, togglePauseEnabled: gameFocused);
        _overlay!.Render(_popup is null ? _pipeline.ReadOverlay(game) : null, _preferences);
    }

    private void OpenInput()
    {
        if (_exiting || _paused || _pipeline!.GetActiveGame() is not { } game)
            return;

        if (_popup is not null)
        {
            _popup.FocusInput();
            RefreshUi();
            return;
        }

        var source = _preferences.Source;
        var target = _preferences.Target;
        var popup = new InputPopupWindow(source, target,
            (text, token) => TranslateInput(text, target, source, token), Clipboard.SetText, ClientLog.Write);
        _popup = popup;
        popup.Activated += (_, _) =>
        {
            if (!_exiting)
                RefreshUi();
        };
        popup.Deactivated += (_, _) =>
        {
            if (!_exiting)
                _ = Dispatcher.InvokeAsync(RefreshUi, DispatcherPriority.Background);
        };
        popup.Closed += (_, _) =>
        {
            _popup = null;
            // Re-evaluate once Windows has finished restoring foreground focus after close.
            if (!_exiting)
                _ = Dispatcher.InvokeAsync(RefreshUi, DispatcherPriority.Background);
        };
        RefreshUi();
        popup.Open(game);
    }

    private Task<string> TranslateInput(string text, TranslationLanguage inputLanguage, TranslationLanguage outputLanguage,
        CancellationToken popupCancellation)
    {
        _pendingInputs.RemoveAll(task => task.IsCompleted);
        var operation = TranslateAsync();
        _pendingInputs.Add(operation);
        return operation;

        async Task<string> TranslateAsync()
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(popupCancellation, _shutdown.Token);
            return await _inputTranslator!.TranslateAsync(text, inputLanguage.GetCode(), outputLanguage.GetCode(), lifetime.Token)
                .ConfigureAwait(false);
        }
    }

    private void ChangeSource(TranslationLanguage source)
    {
        if (source == _preferences.Source)
            return;
        var target = source == _preferences.Target ? _preferences.Source : _preferences.Target;
        ApplyLanguages(source, target);
    }

    private void ChangeTarget(TranslationLanguage target)
    {
        if (target == _preferences.Target)
            return;
        var source = target == _preferences.Source ? _preferences.Target : _preferences.Source;
        ApplyLanguages(source, target);
    }

    private void ApplyLanguages(TranslationLanguage source, TranslationLanguage target)
    {
        _preferences = _preferences with { Source = source, Target = target };
        _pipeline!.SetMode(source, target, _paused);
        _popup?.Close();
        SavePreferences();
        RefreshUi();
    }

    private void ChangeFont(double size)
    {
        _preferences = _preferences with { OverlayFontSize = size };
        SavePreferences();
        RefreshUi();
    }

    private void SavePreferences()
    {
        if (!_preferencesStore!.Save(_preferences))
            _tray!.Notify("Could not save settings. Changes apply for this session only.", warning: true);
        _tray!.Update(_preferences, _paused);
    }

    private void TogglePause()
    {
        if (_exiting)
            return;
        _paused = !_paused;
        _pipeline!.SetMode(_preferences.Source, _preferences.Target, _paused);
        if (_paused)
            _popup?.Close();
        ClientLog.Write(_paused ? "Translation paused." : "Translation resumed.");
        _tray!.Update(_preferences, _paused);
        RefreshUi();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _exiting = true;
        _uiTimer?.Stop();
        _popup?.Close();
        _hotKey?.Dispose();
        _tray?.Dispose();
        _shutdown.Cancel();
        _pipelineTask?.GetAwaiter().GetResult();
        try
        {
            // These transport tasks never resume on the UI thread. Drain them before disposing the shared proxy.
            Task.WhenAll(_pendingInputs).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is ProxyApiException or ArgumentException)
        {
            ClientLog.Write($"Input stopped on exit: {ex.Message}");
        }
        _proxy?.Dispose();
        _shutdown.Dispose();
        if (_instanceMutex is not null)
        {
            try
            {
                _instanceMutex.ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Ignore if mutex was not owned by this thread.
            }
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }
        base.OnExit(e);
    }

    private void ShowStartupError(string message)
    {
        MessageBox.Show(message, "Deadly Trick Translator", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}

