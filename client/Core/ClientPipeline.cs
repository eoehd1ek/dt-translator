using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using DeadlyTrickTranslator.Capture;
using DeadlyTrickTranslator.Ocr;
using DeadlyTrickTranslator.Translation;

namespace DeadlyTrickTranslator.Core;

internal sealed class ClientPipeline(ClientSettings settings, Action<string> log)
{
    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan OcrInterval = TimeSpan.FromSeconds(0.8);
    private const int MaxLineCharacters = 200;

    private readonly GameWindowTracker _tracker = new();
    private readonly LruTranslationCache _cache = new();
    private GameWindow? _window;
    private OcrFrame? _frame;

    private sealed record OcrFrame(GameWindow Window, Rectangle ClientBounds, OcrLine[] Lines);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var engine = new RapidOcrEngine();
        using var proxy = CreateProxy();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var debugWriter = settings.SaveDebugCapture
            ? new DebugCaptureWriter(Path.Combine(ClientSettings.LocalDataDirectory, "capture-debug"), log)
            : null;
        var capture = new ChatCapture(_tracker, settings.NormalizedRect, debugWriter);
        var worker = proxy is null ? null : new OcrTranslationWorker(proxy, _cache, settings.OcrSource, settings.OcrTarget, log);

        var discovery = TrackGameAsync(lifetime.Token);
        var ocr = CaptureAsync(capture, engine, worker, lifetime.Token);
        var translation = worker?.RunAsync(ReadLatestLines, lifetime.Token) ?? Task.Delay(Timeout.Infinite, lifetime.Token);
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

    private ProxyApiClient? CreateProxy()
    {
        if (string.IsNullOrWhiteSpace(settings.AppToken))
        {
            log("AppToken is not configured; running local OCR only.");
            return null;
        }

        return new ProxyApiClient(settings.ServerUrl, settings.AppToken, log);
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
            var window = Volatile.Read(ref _window);
            if (window is not null && _tracker.GetVisibleClientBounds(window) is { } client)
            {
                try
                {
                    var started = Stopwatch.GetTimestamp();
                    using var image = capture.Capture(window, client, out var region);
                    if (image is not null)
                    {
                        var lines = ToOcrLines(engine.ReadLines(image, cancellationToken));
                        if (ReferenceEquals(window, Volatile.Read(ref _window)) && _tracker.GetVisibleClientBounds(window) == client)
                        {
                            Volatile.Write(ref _frame, new OcrFrame(window, client, lines));
                            var output = lines.Select(line => (Source: line.Text,
                                Translation: _cache.TryGet(line.Key, out var translated) ? translated : null)).ToArray();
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

    private IReadOnlyList<OcrLine> ReadLatestLines()
    {
        var frame = Volatile.Read(ref _frame);
        return frame is not null && ReferenceEquals(frame.Window, Volatile.Read(ref _window))
            && _tracker.GetVisibleClientBounds(frame.Window) == frame.ClientBounds ? frame.Lines : [];
    }

    private OcrLine[] ToOcrLines(string[] rawLines)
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
                result.Add(new OcrLine(new TranslationKey(settings.OcrTarget, normalized), text, length));
        }
        return result.ToArray();
    }
}
