using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

namespace DeadlyTrickTranslator.Translation;

internal sealed record TranslationRequest(string Mode, string Source, string Target, IReadOnlyList<TranslationMessage> Messages);
internal sealed record TranslationMessage(long Id, string Text);
internal sealed record TranslationResponse(TranslationMessage[] Translations);
internal sealed class ProxyApiException(string message, bool retryable, bool checkAvailability = false) : Exception(message)
{
    public bool Retryable { get; } = retryable;
    public bool CheckAvailability { get; } = checkAvailability;
}

internal sealed class ProxyApiClient : IDisposable
{
    private static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(2.2);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1.2);
    private static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan HealthCheckInterval = TimeSpan.FromSeconds(10);
    private const int MaxRetries = 2;

    private readonly HttpClient _httpClient;
    private readonly Uri _endpoint;
    private readonly Uri _healthEndpoint;
    private readonly string _token;
    private readonly Action<string> _log;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _inFlight = new(1, 1);
    private long? _lastSend;
    private long? _lastHealthCheck;
    private volatile bool _serverUnavailable;

    public bool ServerUnavailable => _serverUnavailable;

    public ProxyApiClient(string serverUrl, string appToken, Action<string> log,
        HttpMessageHandler? handler = null, TimeProvider? clock = null)
    {
        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var server) || server.UserInfo.Length != 0
            || !(server.Scheme == Uri.UriSchemeHttps || (server.IsLoopback && server.Scheme == Uri.UriSchemeHttp)))
            throw new ArgumentException("ServerUrl must use HTTPS (HTTP is allowed only for localhost).");
        if (string.IsNullOrWhiteSpace(appToken) || appToken.Any(c => c < '!' || c > '~'))
            throw new ArgumentException("AppToken must be a non-empty token with no spaces or control characters.");

        _endpoint = new Uri(server, "/api/v1/translate");
        _healthEndpoint = new Uri(server, "/healthz");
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
                    var translations = await PostAsync(request, attempt, cancellationToken).ConfigureAwait(false);
                    _serverUnavailable = false;
                    _lastHealthCheck = null;
                    return translations;
                }
                catch (ProxyApiException ex) when (ex.Retryable && attempt < MaxRetries)
                {
                    _log($"{ex.Message} Retry {attempt + 1}/{MaxRetries}.");
                    await Task.Delay(RetryDelay, _clock, cancellationToken).ConfigureAwait(false);
                }
                catch (ProxyApiException ex) when (ex.CheckAvailability)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (_lastHealthCheck is not { } checkedAt || _clock.GetElapsedTime(checkedAt) >= HealthCheckInterval)
                    {
                        _serverUnavailable = await IsHealthEndpointUnavailableAsync(cancellationToken).ConfigureAwait(false);
                        _lastHealthCheck = _clock.GetTimestamp();
                    }
                    if (_serverUnavailable)
                    {
                        _log(ex.Message);
                        throw new ProxyApiException("Cannot reach the translation server. Check your connection and try again.", retryable: false);
                    }
                    throw;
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
                throw new ProxyApiException($"Proxy returned HTTP {(int)response.StatusCode}.", retryable,
                    checkAvailability: (int)response.StatusCode >= 500);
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
            throw new ProxyApiException("Proxy request timed out.", retryable: true, checkAvailability: true);
        }
        catch (HttpRequestException ex)
        {
            throw new ProxyApiException($"Proxy connection failed ({ex.HttpRequestError}).", ex.InnerException is TimeoutException,
                checkAvailability: true);
        }
        catch (JsonException)
        {
            throw InvalidResponse();
        }
    }

    private static ProxyApiException InvalidResponse() => new("Proxy returned an invalid translation batch.", retryable: false);

    private async Task<bool> IsHealthEndpointUnavailableAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(HealthTimeout);
        try
        {
            using var response = await _httpClient.GetAsync(_healthEndpoint, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            _log($"Proxy health returned HTTP {(int)response.StatusCode}.");
            // A blocked or not-yet-deployed probe (such as 403/404) is inconclusive.
            return (int)response.StatusCode >= 500;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _log("Proxy health check timed out.");
            return true;
        }
        catch (HttpRequestException ex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _log($"Proxy health connection failed ({ex.HttpRequestError}).");
            return true;
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
        _inFlight.Dispose();
    }
}
