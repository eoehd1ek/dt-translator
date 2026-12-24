namespace DeadlyTrickTranslator.Translation;

internal sealed class InputTranslator(ProxyApiClient? proxy, LruTranslationCache cache)
{
    public async Task<string> TranslateAsync(string original, string sourceLanguage, string targetLanguage, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string text = original.Trim();
        if (text.Length == 0 || text.EnumerateRunes().Count() > 200 || text.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException("Enter one line of up to 200 characters.");

        if (TranslationFilter.ShouldBypass(text, targetLanguage))
            return text;

        var key = new TranslationKey(targetLanguage, TextNormalizer.Normalize(text));
        if (key.NormalizedText.Length > 0 && cache.TryGet(key, out var cached))
        {
            CacheReverseIfAbsent(sourceLanguage, targetLanguage, cached, text);
            return cached;
        }
        if (proxy is null)
            throw new ProxyApiException("Translation server is not configured.", retryable: false);

        const long id = 1;
        var request = new TranslationRequest("INPUT", sourceLanguage, targetLanguage, [new(id, text)]);
        var response = await proxy.TranslateAsync(_ => request, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        var result = response![id];
        if (key.NormalizedText.Length > 0)
            cache.Put(key, result);
        CacheReverseIfAbsent(sourceLanguage, targetLanguage, result, text);
        return result;
    }

    private void CacheReverseIfAbsent(string sourceLanguage, string targetLanguage, string translated, string original)
    {
        if (string.IsNullOrWhiteSpace(sourceLanguage)
            || string.Equals(sourceLanguage, "auto", StringComparison.OrdinalIgnoreCase)
            || string.Equals(sourceLanguage, targetLanguage, StringComparison.OrdinalIgnoreCase)
            || !TranslationFilter.NeedsTranslation(translated))
            return;

        var reverseNormalized = TextNormalizer.Normalize(translated);
        if (reverseNormalized.Length > 0)
            cache.PutIfAbsent(new TranslationKey(sourceLanguage, reverseNormalized), original);
    }
}
