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
internal sealed record OverlayBlock(NormalizedRect Bounds, string TranslatedText, string? SpeakerText = null);
internal sealed record OverlayFrame(Rectangle Viewport, OverlayBlock[] Blocks, bool ServerConfigured, bool ServerUnavailable, bool Paused);

internal sealed class ClientPipeline(ClientSettings settings, TranslationLanguage source, TranslationLanguage target,
    ProxyApiClient? proxy, LruTranslationCache cache, Action<string> log)
{
    private static readonly TimeSpan DiscoveryInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan OcrInterval = TimeSpan.FromSeconds(0.8);
    private const int MaxLineCharacters = 200;

    private readonly GameWindowTracker _tracker = new();
    private CaptureMode _mode = new(source, target, false);
    private GameWindow? _window;
    private OcrFrame? _frame;

    private sealed record CaptureMode(TranslationLanguage Source, TranslationLanguage Target, bool Paused);
    private sealed record OcrFrame(ActiveGame Game, CaptureMode Mode, OcrBatchFrame Batch);

    public void SetMode(TranslationLanguage source, TranslationLanguage target, bool paused) =>
        Volatile.Write(ref _mode, new CaptureMode(source, target, paused));

    public ActiveGame? GetActiveGame()
    {
        var window = Volatile.Read(ref _window);
        return window is not null && _tracker.GetVisibleClientBounds(window) is { Width: > 0, Height: > 0 } bounds
            ? new ActiveGame(window, bounds) : null;
    }

    public OverlayFrame? ReadOverlay(ActiveGame? game)
    {
        if (game is null)
            return null;
        var viewport = ViewportGeometry.Centered16By9(game.ClientBounds);
        if (viewport.Width <= 0 || viewport.Height <= 0)
            return null;

        var mode = Volatile.Read(ref _mode);
        if (mode.Paused)
            return new OverlayFrame(viewport, [], proxy is not null, proxy?.ServerUnavailable == true, Paused: true);

        var frame = Volatile.Read(ref _frame);
        OverlayBlock[] blocks = frame?.Game == game && ReferenceEquals(frame.Mode, mode)
            ? BuildOverlayBlocks(frame.Batch.Lines, frame.Batch.TargetLanguage)
            : [];
        return new OverlayFrame(viewport, blocks, proxy is not null, proxy?.ServerUnavailable == true, Paused: false);
    }

    private OverlayBlock[] BuildOverlayBlocks(IReadOnlyList<OcrLine> lines, string targetLanguage)
    {
        var blocks = new List<OverlayBlock>(lines.Count);
        string? pendingSpeaker = null;
        foreach (var line in lines)
        {
            if (line.Kind == ChatBlockKind.Nickname)
            {
                pendingSpeaker = cache.TryGet(line.Key, out var translatedNick)
                    ? translatedNick.Trim()
                    : line.Text.Trim();
                continue;
            }

            if (cache.TryGet(line.Key, out var translatedMsg))
            {
                var speaker = string.IsNullOrWhiteSpace(pendingSpeaker) ? null : pendingSpeaker;
                blocks.Add(new OverlayBlock(line.Bounds, translatedMsg, speaker));
            }
            else if (TranslationFilter.ShouldBypass(line.Text, targetLanguage))
            {
                var speaker = string.IsNullOrWhiteSpace(pendingSpeaker) ? null : pendingSpeaker;
                blocks.Add(new OverlayBlock(line.Bounds, line.Text, speaker));
            }
            pendingSpeaker = null;
        }
        return blocks.ToArray();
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
                        var viewport = ViewportGeometry.Centered16By9(game.ClientBounds);
                        var actualRoi = ToNormalizedRoi(region, viewport, settings.NormalizedRect);
                        var grouped = ChatBlockGrouper.Group(engine.ReadLines(image, mode.Source, cancellationToken), actualRoi, MaxLineCharacters);
                        using var messagePanel = capture.CaptureMessagePanel(game.Window, game.ClientBounds, out var panelRegion);
                        if (messagePanel is not null)
                        {
                            var panelRoi = ToNormalizedRoi(panelRegion, viewport, ChatCapture.MessagePanelRect);
                            var panelGrouped = ChatBlockGrouper.Group(engine.ReadLines(messagePanel, mode.Source, cancellationToken),
                                panelRoi, MaxLineCharacters, detectNicknames: false);
                            if (panelGrouped.Length > 0)
                                grouped = [.. grouped, .. panelGrouped];
                        }
                        string targetCode = mode.Target.GetCode();
                        var lines = ToOcrLines(grouped, targetCode);
                        if (ReferenceEquals(mode, Volatile.Read(ref _mode)) && GetActiveGame() == game)
                        {
                            Volatile.Write(ref _frame, new OcrFrame(game, mode, new OcrBatchFrame(mode.Source.GetCode(), targetCode, lines)));
                            var output = lines.Select(line => (Source: line.Text,
                                Translation: cache.TryGet(line.Key, out var translated) ? translated : null)).ToArray();
                            if (region != lastRegion || !output.SequenceEqual(previousOutput))
                            {
                                log($"OCR ROI {region.X},{region.Y} {region.Width}x{region.Height} -> {image.Width}x{image.Height}: "
                                    + $"{lines.Length} block(s), {output.Count(line => line.Translation is not null)} cache hit(s), "
                                    + $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
                                if (settings.LogChatText)
                                    foreach (var line in lines)
                                    {
                                        var translated = cache.TryGet(line.Key, out var hit) ? hit : null;
                                        log(translated is null
                                            ? $"OCR [{line.Kind}]: {line.Text}"
                                            : $"OCR [{line.Kind}]: {line.Text} => {translated}");
                                    }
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

            if (mode.Paused || GetActiveGame() is null)
                Volatile.Write(ref _frame, null);
            if (lastRegion is not null && (mode.Paused || GetActiveGame() is null))
                log("OCR paused: game capture is not available.");
            if (mode.Paused || GetActiveGame() is null)
            {
                lastRegion = null;
                previousOutput = [];
            }
        } while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
    }

    private OcrBatchFrame? ReadLatestBatch()
    {
        var frame = Volatile.Read(ref _frame);
        return frame is not null && ReferenceEquals(frame.Mode, Volatile.Read(ref _mode))
            && frame.Game == GetActiveGame() ? frame.Batch : null;
    }

    private static NormalizedRect ToNormalizedRoi(Rectangle region, Rectangle viewport, NormalizedRect fallback) =>
        viewport.Width > 0 && viewport.Height > 0
            ? new NormalizedRect(
                (double)(region.Left - viewport.Left) / viewport.Width,
                (double)(region.Top - viewport.Top) / viewport.Height,
                (double)region.Width / viewport.Width,
                (double)region.Height / viewport.Height)
            : fallback;

    private static OcrLine[] ToOcrLines(ChatTextBlock[] blocks, string targetLanguage)
    {
        var result = new List<OcrLine>(blocks.Length);
        foreach (var block in blocks)
        {
            var text = block.Text.Trim();
            int length = text.EnumerateRunes().Count();
            if (length is 0 or > MaxLineCharacters)
                continue;

            var normalized = TextNormalizer.Normalize(text);
            if (normalized.Length > 0)
                result.Add(new OcrLine(new TranslationKey(targetLanguage, normalized), text, length, block.Bounds, block.Kind));
        }
        return result.ToArray();
    }
}
