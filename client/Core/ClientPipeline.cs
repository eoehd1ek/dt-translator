using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using DeadlyTrickTranslator.Capture;
using DeadlyTrickTranslator.Ocr;
using DeadlyTrickTranslator.Translation;

namespace DeadlyTrickTranslator.Core;

internal sealed record ActiveGame(GameWindow Window, Rectangle ClientBounds);
internal sealed record OverlayFrame(Rectangle Viewport, Rectangle ChatRegion, string[] Translations, bool ServerConfigured);

internal sealed class ClientPipeline(ClientSettings settings, RoomMode room, ProxyApiClient? proxy,
    LruTranslationCache cache, Action<string> log)
{
    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan OcrInterval = TimeSpan.FromSeconds(0.8);
    private const int MaxLineCharacters = 200;

    private readonly GameWindowTracker _tracker = new();
    private CaptureMode _mode = new(room, false);
    private GameWindow? _window;
    private OcrFrame? _frame;

    private sealed record CaptureMode(RoomMode Room, bool Paused);
    private sealed record OcrFrame(ActiveGame Game, CaptureMode Mode, OcrBatchFrame Batch);

    public void SetMode(RoomMode room, bool paused) => Volatile.Write(ref _mode, new CaptureMode(room, paused));

    public ActiveGame? GetActiveGame()
    {
        var window = Volatile.Read(ref _window);
        return window is not null && _tracker.GetVisibleClientBounds(window) is { Width: > 0, Height: > 0 } bounds
            ? new ActiveGame(window, bounds) : null;
    }

    public OverlayFrame? ReadOverlay(ActiveGame? game)
    {
        var mode = Volatile.Read(ref _mode);
        if (game is null || mode.Paused)
            return null;
        var viewport = ViewportGeometry.Centered16By9(game.ClientBounds);
        if (viewport.Width <= 0 || viewport.Height <= 0)
            return null;

        var frame = Volatile.Read(ref _frame);
        string[] translations = frame?.Game == game && ReferenceEquals(frame.Mode, mode)
            ? frame.Batch.Lines.Select(line => cache.TryGet(line.Key, out var text) ? text : null).OfType<string>().ToArray()
            : [];
        return new OverlayFrame(viewport, settings.NormalizedRect.ToPixels(viewport), translations, proxy is not null);
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var engine = new RapidOcrEngine();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var debugWriter = settings.SaveDebugCapture
            ? new DebugCaptureWriter(Path.Combine(ClientSettings.LocalDataDirectory, "capture-debug"), log)
            : null;
        var capture = new ChatCapture(_tracker, settings.NormalizedRect, debugWriter);
        var worker = proxy is null ? null : new OcrTranslationWorker(proxy, cache, log);

        var discovery = TrackGameAsync(lifetime.Token);
        var ocr = CaptureAsync(capture, engine, worker, lifetime.Token);
        var translation = worker?.RunAsync(ReadLatestBatch, lifetime.Token) ?? Task.Delay(Timeout.Infinite, lifetime.Token);
        try
        {
            await await Task.WhenAny(discovery, ocr, translation).ConfigureAwait(false);
        }
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            try
            {
                await Task.WhenAll(discovery, ocr, translation).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
            {
                // Each loop owns its resources until it has stopped.
            }
        }
    }

    private async Task TrackGameAsync(CancellationToken cancellationToken)
    {
        GameWindow? previous = null;
        log("WaitingForGame: looking for DeadlyTrick (3s interval).");
        using var timer = new PeriodicTimer(DiscoveryInterval);
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var next = _tracker.Find();
            if (next == previous)
                continue;

            Volatile.Write(ref _window, next);
            log(next is null ? "WaitingForGame: game window closed."
                : $"GameRunning: PID {next.ProcessId}, HWND 0x{next.Handle:X} (0.8s OCR interval).");
            previous = next;
        } while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
    }

    private async Task CaptureAsync(ChatCapture capture, RapidOcrEngine engine, OcrTranslationWorker? worker,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(OcrInterval);
        Rectangle? lastRegion = null;
        var previousOutput = Array.Empty<(string Source, string? Translation)>();
        string? lastCaptureError = null;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mode = Volatile.Read(ref _mode);
            if (!mode.Paused && GetActiveGame() is { } game)
            {
                try
                {
                    var started = Stopwatch.GetTimestamp();
                    using var image = capture.Capture(game.Window, game.ClientBounds, out var region);
                    if (image is not null)
                    {
                        var lines = ToOcrLines(engine.ReadLines(image, cancellationToken));
                        if (ReferenceEquals(mode, Volatile.Read(ref _mode)) && GetActiveGame() == game)
                        {
                            Volatile.Write(ref _frame, new OcrFrame(game, mode, new OcrBatchFrame(mode.Room.GetCode(), lines)));
                            var output = lines.Select(line => (Source: line.Text,
                                Translation: cache.TryGet(line.Key, out var translated) ? translated : null)).ToArray();
                            if (region != lastRegion || !output.SequenceEqual(previousOutput))
                            {
                                log($"OCR ROI {region.X},{region.Y} {region.Width}x{region.Height} -> {image.Width}x{image.Height}: "
                                    + $"{lines.Length} line(s), {output.Count(line => line.Translation is not null)} cache hit(s), "
                                    + $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
                                if (settings.LogChatText)
                                    foreach (var line in output)
                                        log(line.Translation is null ? $"OCR: {line.Source}" : $"OCR: {line.Source} => {line.Translation}");
                                lastRegion = region;
                                previousOutput = output;
                            }
                            lastCaptureError = null;
                            worker?.NotifyFrame();
                            continue;
                        }
                    }
                }
                catch (Exception ex) when (ex is Win32Exception or InvalidOperationException
                    or Microsoft.ML.OnnxRuntime.OnnxRuntimeException or IOException)
                {
                    if (lastCaptureError != ex.Message)
                        log($"Capture/OCR failed: {ex.Message}");
                    lastCaptureError = ex.Message;
                }
            }

            Volatile.Write(ref _frame, null);
            if (lastRegion is not null)
                log("OCR paused: game capture is not available.");
            lastRegion = null;
            previousOutput = [];
        } while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
    }

    private OcrBatchFrame? ReadLatestBatch()
    {
        var frame = Volatile.Read(ref _frame);
        return frame is not null && ReferenceEquals(frame.Mode, Volatile.Read(ref _mode))
            && frame.Game == GetActiveGame() ? frame.Batch : null;
    }

    private static OcrLine[] ToOcrLines(string[] rawLines)
    {
        var result = new List<OcrLine>(rawLines.Length);
        foreach (var raw in rawLines)
        {
            var text = raw.Trim();
            int length = text.EnumerateRunes().Count();
            if (length is 0 or > MaxLineCharacters)
                continue;

            var normalized = TextNormalizer.Normalize(text);
            if (normalized.Length > 0)
                result.Add(new OcrLine(new TranslationKey("ko", normalized), text, length));
        }
        return result.ToArray();
    }
}
