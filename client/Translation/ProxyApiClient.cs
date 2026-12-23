using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace DeadlyTrickTranslator.Translation;

internal sealed record TranslationRequest(string Mode, string Source, string Target, IReadOnlyList<TranslationMessage> Messages);
internal sealed record TranslationMessage(long Id, string Text);
internal sealed record TranslationResponse(TranslationMessage[] Translations);
internal sealed class ProxyApiException(string message, bool retryable) : Exception(message)
{
    public bool Retryable { get; } = retryable;
}

internal sealed class ProxyApiClient : IDisposable
{
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(2.2);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1.2);
    private const int MaxRetries = 2;

    private readonly HttpClient _httpClient;
    private readonly Uri _endpoint;
    private readonly string _token;
    private readonly Action<string> _log;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _inFlight = new(1, 1);
    private long? _lastSend;

    public ProxyApiClient(string serverUrl, string appToken, Action<string> log,
        HttpMessageHandler? handler = null, TimeProvider? clock = null)
    {
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var server) || server.UserInfo.Length != 0
            || !(server.Scheme == Uri.UriSchemeHttps || (server.IsLoopback && server.Scheme == Uri.UriSchemeHttp)))
            throw new ArgumentException("ServerUrl must use HTTPS (HTTP is allowed only for localhost).");
        if (string.IsNullOrWhiteSpace(appToken) || appToken.Any(c => c < '!' || c > '~'))
            throw new ArgumentException("AppToken must be a non-empty token with no spaces or control characters.");

        _endpoint = new Uri(server, "/api/v1/translate");
        _token = appToken;
        _log = log;
        _clock = clock ?? TimeProvider.System;
        _httpClient = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 256 * 1024
        };
    }

    public async Task<IReadOnlyDictionary<long, string>?> TranslateAsync(
        Func<TranslationRequest?, TranslationRequest?> selectRequest, CancellationToken cancellationToken)
    {
        await _inFlight.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            TranslationRequest? request = null;
            for (int attempt = 0; ; attempt++)
            {
                // Check the monotonic clock again after a delay; timer granularity can wake it early.
                while (_lastSend is { } last)
                {
                    var wait = MinimumInterval - _clock.GetElapsedTime(last);
                    if (wait <= TimeSpan.Zero)
                        break;
                    await Task.Delay(wait, _clock, cancellationToken).ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
                request = selectRequest(request);
                if (request is null)
                    return null;

                try
                {
                    return await PostAsync(request, attempt, cancellationToken).ConfigureAwait(false);
                }
                catch (ProxyApiException ex) when (ex.Retryable && attempt < MaxRetries)
                {
                    _log($"{ex.Message} Retry {attempt + 1}/{MaxRetries}.");
                    await Task.Delay(RetryDelay, _clock, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _inFlight.Release();
        }
    }

    private async Task<IReadOnlyDictionary<long, string>> PostAsync(
        TranslationRequest batch, int attempt, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _endpoint) { Content = JsonContent.Create(batch) };
        request.Headers.Add("X-App-Token", _token);
        _log($"Proxy {batch.Mode}: {batch.Messages.Count} line(s), attempt {attempt + 1}.");

        try
        {
            _lastSend = _clock.GetTimestamp();
            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                bool retryable = response.StatusCode is HttpStatusCode.BadGateway
                    or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
                throw new ProxyApiException($"Proxy returned HTTP {(int)response.StatusCode}.", retryable);
            }

            var body = await response.Content.ReadFromJsonAsync<TranslationResponse>(cancellationToken).ConfigureAwait(false);
            var expected = batch.Messages.Select(message => message.Id).ToHashSet();
            var translations = new Dictionary<long, string>(expected.Count);
            if (body?.Translations is not { } entries || entries.Length != expected.Count)
                throw InvalidResponse();
            foreach (var entry in entries)
            {
                if (entry is null || !expected.Contains(entry.Id) || string.IsNullOrWhiteSpace(entry.Text)
                    || !translations.TryAdd(entry.Id, entry.Text))
                    throw InvalidResponse();
            }

            return translations;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProxyApiException("Proxy request timed out.", retryable: true);
        }
        catch (HttpRequestException ex)
        {
            throw new ProxyApiException($"Proxy connection failed ({ex.HttpRequestError}).", ex.InnerException is TimeoutException);
        }
        catch (JsonException)
        {
            throw InvalidResponse();
        }
    }

    private static ProxyApiException InvalidResponse() => new("Proxy returned an invalid translation batch.", retryable: false);

    public void Dispose()
    {
        _httpClient.Dispose();
        _inFlight.Dispose();
    }
}
