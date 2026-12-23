using System.Text;

namespace DeadlyTrickTranslator.Translation;

internal sealed class InputTranslator(ProxyApiClient? proxy, LruTranslationCache cache)
{
    public async Task<string> TranslateAsync(string original, string sourceLanguage, string targetLanguage, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string text = original.Trim();
        if (text.Length == 0 || text.EnumerateRunes().Count() > 200 || text.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException("Enter one line of up to 200 characters.");

        var key = new TranslationKey(targetLanguage, TextNormalizer.Normalize(text));
        if (key.NormalizedText.Length > 0 && cache.TryGet(key, out var cached))
            return cached;
        if (proxy is null)
            throw new ProxyApiException("Translation server is not configured.", retryable: false);

        const long id = 1;
        var request = new TranslationRequest("INPUT", sourceLanguage, targetLanguage, [new(id, text)]);
        var response = await proxy.TranslateAsync(_ => request, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var result = response![id];
        if (key.NormalizedText.Length > 0)
            cache.Put(key, result);
        return result;
    }
}
