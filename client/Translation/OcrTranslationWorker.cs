using System.Threading.Channels;
using DeadlyTrickTranslator.Capture;
using DeadlyTrickTranslator.Ocr;

namespace DeadlyTrickTranslator.Translation;

internal sealed record OcrLine(TranslationKey Key, string Text, int CharacterCount, NormalizedRect Bounds, ChatBlockKind Kind);
internal sealed record OcrBatchFrame(string SourceLanguage, string TargetLanguage, IReadOnlyList<OcrLine> Lines);

internal sealed class OcrTranslationWorker(ProxyApiClient proxy, LruTranslationCache cache,
    Action<string> log, TimeProvider? clock = null)
{
    private static readonly TimeSpan FailureHold = TimeSpan.FromSeconds(15);
    private const int MaxBatchLines = 8;
    private const int MaxBatchCharacters = 450;

    // This channel only wakes the worker. Frames are read at send time, not queued.
    private readonly Channel<bool> _updated = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        SingleReader = true,
        SingleWriter = true,
        FullMode = BoundedChannelFullMode.DropWrite
    });
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<TranslationKey, long> _failedAt = new();

    public void NotifyFrame() => _updated.Writer.TryWrite(true);

    public async Task RunAsync(Func<OcrBatchFrame?> readLatestFrame, CancellationToken cancellationToken)
    {
        await foreach (var _ in _updated.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            foreach (var (key, timestamp) in _failedAt)
                if (_clock.GetElapsedTime(timestamp) >= FailureHold)
                    _failedAt.Remove(key);

            if (readLatestFrame() is not { } latest || !latest.Lines.Any(line => IsEligible(line, latest.TargetLanguage)))
                continue;

            var sent = new Dictionary<long, TranslationKey>();
            try
            {
                var result = await proxy.TranslateAsync(previous => SelectRequest(previous, readLatestFrame(), sent),
                    cancellationToken).ConfigureAwait(false);
                if (result is null)
                    continue;

                foreach (var (id, text) in result)
                    cache.Put(sent[id], text);
                log($"Proxy translated {result.Count} line(s).");
                if (readLatestFrame() is { } next && next.Lines.Any(line => IsEligible(line, next.TargetLanguage)))
                    NotifyFrame();
            }
            catch (ProxyApiException ex)
            {
                var failedAt = _clock.GetTimestamp();
                foreach (var key in sent.Values)
                    _failedAt[key] = failedAt;
                log($"{ex.Message} Holding {sent.Count} OCR key(s) for {FailureHold.TotalSeconds:0}s.");
            }
        }
    }

    private TranslationRequest? SelectRequest(TranslationRequest? previous, OcrBatchFrame? frame,
        Dictionary<long, TranslationKey> sent)
    {
        if (frame is null)
            return null;

        if (previous is not null)
        {
            // Retry only original blocks that still appear in the latest frame.
            if (previous.Source != frame.SourceLanguage || previous.Target != frame.TargetLanguage)
                return null;
            var visibleKeys = frame.Lines.Select(line => line.Key).ToHashSet();
            var remaining = previous.Messages.Where(message => visibleKeys.Contains(sent[message.Id])).ToArray();
            if (remaining.Length == 0)
                return null;
            foreach (var message in previous.Messages)
                if (!visibleKeys.Contains(sent[message.Id]))
                    sent.Remove(message.Id);
            return previous with { Messages = remaining };
        }

        var messages = new List<TranslationMessage>();
        var selected = new HashSet<TranslationKey>();
        int characters = 0;
        foreach (var line in frame.Lines)
        {
            if (characters + line.CharacterCount > MaxBatchCharacters || !IsEligible(line, frame.TargetLanguage) || !selected.Add(line.Key))
                continue;
            long id = messages.Count + 1;
            sent.Add(id, line.Key);
            messages.Add(new TranslationMessage(id, line.Text));
            characters += line.CharacterCount;
            if (messages.Count == MaxBatchLines)
                break;
        }
        return messages.Count == 0 ? null : new TranslationRequest("OCR", frame.SourceLanguage, frame.TargetLanguage, messages);
    }

    private bool IsEligible(OcrLine line, string targetLanguage) =>
        !TranslationFilter.ShouldBypass(line.Text, targetLanguage)
        && (!_failedAt.TryGetValue(line.Key, out var timestamp)
            || _clock.GetElapsedTime(timestamp) >= FailureHold)
        && !cache.TryGet(line.Key, out _);
}
