using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace SensorMonitor.Ingest.Ml;

public interface IMlClient
{
    Task<ScoreResponse> ScoreAsync(string deviceId, IReadOnlyList<WindowPoint> window,
                                   CancellationToken ct = default);

    Task<bool> IsHealthyAsync(CancellationToken ct = default);
}

/// <summary>
/// N7: typed REST client for the Python FastAPI ML service (POST /score, GET /health).
/// Per-attempt timeout, caller cancellation and bounded retries.
/// </summary>
public sealed class MlClient : IMlClient
{
    private readonly HttpClient _http;
    private readonly MlClientOptions _options;
    private readonly Uri _scoreUrl;
    private readonly Uri _healthUrl;

    public MlClient(HttpClient http, MlClientOptions? options = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _options = options ?? new MlClientOptions();

        if (_options.MaxRetries < 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxRetries < 0");
        if (_options.RequestTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(options), "RequestTimeout <= 0");

        _scoreUrl = new Uri(_options.BaseAddress, "score");
        _healthUrl = new Uri(_options.BaseAddress, "health");
    }

    public Task<ScoreResponse> ScoreAsync(string deviceId, IReadOnlyList<WindowPoint> window,
                                          CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(deviceId);
        ArgumentNullException.ThrowIfNull(window);

        var request = new ScoreRequest(deviceId, window);
        return SendWithRetryAsync(
            attemptCt => _http.PostAsJsonAsync(_scoreUrl, request, attemptCt),
            ReadScoreAsync,
            ct);
    }

    /// <summary>One quick check, no retries. Any failure returns false.</summary>
    public async Task<bool> IsHealthyAsync(CancellationToken ct = default)
    {
        using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attemptCts.CancelAfter(_options.RequestTimeout);
        try
        {
            using var response = await _http.GetAsync(_healthUrl, attemptCts.Token);
            return response.IsSuccessStatusCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return false; }   // our timeout
        catch (HttpRequestException) { return false; }
    }

    private async Task<T> SendWithRetryAsync<T>(
        Func<CancellationToken, Task<HttpResponseMessage>> send,
        Func<HttpResponseMessage, CancellationToken, Task<T>> read,
        CancellationToken ct)
    {
        MlServiceException? last = null;

        for (var attempt = 0; attempt <= _options.MaxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (attempt > 0) await Task.Delay(_options.RetryDelay, ct);

            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(_options.RequestTimeout);

            try
            {
                using var response = await send(attemptCts.Token);

                if (response.IsSuccessStatusCode)
                    return await read(response, attemptCts.Token);

                last = FromStatus(response.StatusCode);
                if (!last.IsRetryable) throw last;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw; // the caller cancelled: never retry, never count as a failure
            }
            catch (OperationCanceledException ex)
            {
                last = new MlServiceException(MlFailureKind.Timeout,
                    $"ML service did not answer within {_options.RequestTimeout.TotalMilliseconds:0} ms.",
                    inner: ex);
            }
            catch (HttpRequestException ex)
            {
                last = new MlServiceException(MlFailureKind.Unavailable,
                    "Could not reach the ML service.", inner: ex);
            }
        }

        throw last!;
    }

    private static MlServiceException FromStatus(HttpStatusCode status)
    {
        var code = (int)status;
        // 5xx, 408 (timeout) and 429 (overloaded) are service-side problems and may pass.
        var retryable = code >= 500
                        || status == HttpStatusCode.RequestTimeout
                        || status == HttpStatusCode.TooManyRequests;

        return new MlServiceException(
            retryable ? MlFailureKind.ServerError : MlFailureKind.ClientError,
            $"ML service returned HTTP {code}.",
            code);
    }

    private static async Task<ScoreResponse> ReadScoreAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await response.Content.ReadFromJsonAsync<ScoreResponse>(ct);
            return body ?? throw new MlServiceException(
                MlFailureKind.InvalidResponse, "ML service returned an empty body.");
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new MlServiceException(
                MlFailureKind.InvalidResponse, "ML service returned an unreadable body.", inner: ex);
        }
    }
}