using System.Net;
using System.Text;
using SensorMonitor.Ingest.Ml;
using Xunit;

namespace SensorMonitor.Tests;

public class MlClientTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _send;
        public int Calls;
        public string? LastMethod, LastPath, LastBody;

        public FakeHandler(Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
            => _send = send;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            var n = Interlocked.Increment(ref Calls);
            LastMethod = request.Method.Method;
            LastPath = request.RequestUri!.AbsolutePath;
            if (request.Content != null) LastBody = await request.Content.ReadAsStringAsync(ct);
            return await _send(n, request, ct);
        }
    }

    private const string OkJson = "{\"score\":0.12,\"is_anomaly\":false,\"model_version\":\"v1\"}";
    private static readonly WindowPoint[] Window = { new("2026-10-29T09:15:30Z", 0.5, 60.1) };

    private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static async Task<HttpResponseMessage> Hang(CancellationToken ct)
    {
        await Task.Delay(Timeout.Infinite, ct);
        return Json(HttpStatusCode.OK, OkJson);
    }

    private static MlClient Make(FakeHandler handler, int retries = 2, int timeoutMs = 200) =>
        new(new HttpClient(handler), new MlClientOptions
        {
            MaxRetries = retries,
            RequestTimeout = TimeSpan.FromMilliseconds(timeoutMs),
            RetryDelay = TimeSpan.Zero
        });

    // ---------- success ----------

    [Fact]
    public async Task Score_sends_expected_request_and_parses_response()
    {
        var handler = new FakeHandler((_, _, _) => Task.FromResult(Json(HttpStatusCode.OK, OkJson)));
        var result = await Make(handler).ScoreAsync("pump1", Window);

        Assert.Equal(0.12, result.Score);
        Assert.False(result.IsAnomaly);
        Assert.Equal("v1", result.ModelVersion);

        Assert.Equal(1, handler.Calls);
        Assert.Equal("POST", handler.LastMethod);
        Assert.Equal("/score", handler.LastPath);
        Assert.Contains("\"device_id\":\"pump1\"", handler.LastBody);
        Assert.Contains("\"window\":[", handler.LastBody);
    }

    [Fact]
    public async Task Server_error_then_success_is_retried()
    {
        var handler = new FakeHandler((n, _, _) => Task.FromResult(
            n == 1 ? Json(HttpStatusCode.ServiceUnavailable, "{}") : Json(HttpStatusCode.OK, OkJson)));

        var result = await Make(handler).ScoreAsync("pump1", Window);

        Assert.Equal(0.12, result.Score);
        Assert.Equal(2, handler.Calls);
    }

    // ---------- failures ----------

    [Fact]
    public async Task Timeout_is_retried_and_then_reported()
    {
        var handler = new FakeHandler((_, _, ct) => Hang(ct));
        var ex = await Assert.ThrowsAsync<MlServiceException>(
            () => Make(handler, retries: 2, timeoutMs: 100).ScoreAsync("pump1", Window));

        Assert.Equal(MlFailureKind.Timeout, ex.Kind);
        Assert.True(ex.IsQualifyingFailure);
        Assert.Equal(3, handler.Calls); // first try + 2 retries
    }

    [Fact]
    public async Task Timeout_then_success_recovers()
    {
        var handler = new FakeHandler((n, _, ct) =>
            n == 1 ? Hang(ct) : Task.FromResult(Json(HttpStatusCode.OK, OkJson)));

        var result = await Make(handler, timeoutMs: 100).ScoreAsync("pump1", Window);

        Assert.Equal(0.12, result.Score);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task Server_error_every_time_is_reported_after_bounded_retries()
    {
        var handler = new FakeHandler((_, _, _) => Task.FromResult(Json(HttpStatusCode.ServiceUnavailable, "{}")));
        var ex = await Assert.ThrowsAsync<MlServiceException>(
            () => Make(handler, retries: 2).ScoreAsync("pump1", Window));

        Assert.Equal(MlFailureKind.ServerError, ex.Kind);
        Assert.Equal(503, ex.StatusCode);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task Client_error_is_not_retried_and_does_not_qualify()
    {
        var handler = new FakeHandler((_, _, _) => Task.FromResult(Json(HttpStatusCode.BadRequest, "{}")));
        var ex = await Assert.ThrowsAsync<MlServiceException>(
            () => Make(handler).ScoreAsync("pump1", Window));

        Assert.Equal(MlFailureKind.ClientError, ex.Kind);
        Assert.False(ex.IsQualifyingFailure);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Network_failure_is_retried_and_reported_as_unavailable()
    {
        var handler = new FakeHandler((_, _, _) => throw new HttpRequestException("connection refused"));
        var ex = await Assert.ThrowsAsync<MlServiceException>(
            () => Make(handler, retries: 2).ScoreAsync("pump1", Window));

        Assert.Equal(MlFailureKind.Unavailable, ex.Kind);
        Assert.True(ex.IsQualifyingFailure);
        Assert.Equal(3, handler.Calls);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    public async Task Invalid_response_body_is_reported_and_not_retried(string body)
    {
        var handler = new FakeHandler((_, _, _) => Task.FromResult(Json(HttpStatusCode.OK, body)));
        var ex = await Assert.ThrowsAsync<MlServiceException>(
            () => Make(handler).ScoreAsync("pump1", Window));

        Assert.Equal(MlFailureKind.InvalidResponse, ex.Kind);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Zero_retries_means_a_single_attempt()
    {
        var handler = new FakeHandler((_, _, _) => Task.FromResult(Json(HttpStatusCode.InternalServerError, "{}")));
        await Assert.ThrowsAsync<MlServiceException>(
            () => Make(handler, retries: 0).ScoreAsync("pump1", Window));

        Assert.Equal(1, handler.Calls);
    }

    // ---------- cancellation ----------

    [Fact]
    public async Task Already_cancelled_token_makes_no_request()
    {
        var handler = new FakeHandler((_, _, _) => Task.FromResult(Json(HttpStatusCode.OK, OkJson)));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Make(handler).ScoreAsync("pump1", Window, cts.Token));

        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Cancellation_during_request_stops_immediately_without_retry()
    {
        var handler = new FakeHandler((_, _, ct) => Hang(ct));
        var client = Make(handler, retries: 2, timeoutMs: 5000);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ScoreAsync("pump1", Window, cts.Token));

        Assert.Equal(1, handler.Calls);
    }

    // ---------- health ----------

    [Fact]
    public async Task Health_is_true_for_200()
    {
        var handler = new FakeHandler((_, _, _) => Task.FromResult(Json(HttpStatusCode.OK, "{\"status\":\"ok\"}")));
        Assert.True(await Make(handler).IsHealthyAsync());
        Assert.Equal("GET", handler.LastMethod);
        Assert.Equal("/health", handler.LastPath);
    }

    [Fact]
    public async Task Health_is_false_for_error_status()
    {
        var handler = new FakeHandler((_, _, _) => Task.FromResult(Json(HttpStatusCode.ServiceUnavailable, "{}")));
        Assert.False(await Make(handler).IsHealthyAsync());
    }

    [Fact]
    public async Task Health_is_false_on_network_error_and_on_timeout()
    {
        var down = new FakeHandler((_, _, _) => throw new HttpRequestException("refused"));
        Assert.False(await Make(down).IsHealthyAsync());

        var slow = new FakeHandler((_, _, ct) => Hang(ct));
        Assert.False(await Make(slow, timeoutMs: 100).IsHealthyAsync());
    }

    // ---------- argument checks ----------

    [Fact]
    public async Task Empty_device_id_is_rejected()
    {
        var handler = new FakeHandler((_, _, _) => Task.FromResult(Json(HttpStatusCode.OK, OkJson)));
        await Assert.ThrowsAsync<ArgumentException>(() => Make(handler).ScoreAsync("", Window));
        Assert.Equal(0, handler.Calls);
    }
}