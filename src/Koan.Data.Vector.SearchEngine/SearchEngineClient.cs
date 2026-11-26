using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Bounded HTTP/JSON client shared by search-engine vector providers.</summary>
public sealed class SearchEngineClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly int _maxResponseBytes;
    private readonly ISearchEngineVectorDialect _dialect;
    private int _disposed;

    public SearchEngineClient(
        IHttpClientFactory factory,
        SearchEngineRoute route,
        SearchEngineVectorOptions options,
        ISearchEngineVectorDialect dialect)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(options);
        _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        _http = factory.CreateClient(dialect.HttpClientName);
        _http.BaseAddress = route.Endpoint;
        _http.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        if (route.ApiKey is not null)
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("ApiKey", route.ApiKey);
        else if (route.Username is not null)
        {
            var token = Convert.ToBase64String(
                Encoding.UTF8.GetBytes($"{route.Username}:{route.Password ?? string.Empty}"));
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        _maxResponseBytes = options.MaxResponseBytes;
    }

    public Task<SearchEngineResponse> Get(string path, string operation, bool allowNotFound, CancellationToken ct) =>
        Send(HttpMethod.Get, path, null, null, operation, readOnly: true, allowNotFound, allowBadRequest: false, ct);

    public Task<SearchEngineResponse> Put(
        string path,
        byte[] body,
        string operation,
        bool allowBadRequest,
        CancellationToken ct) =>
        Send(HttpMethod.Put, path, body, "application/json", operation, readOnly: false,
            allowNotFound: false, allowBadRequest, ct);

    public Task<SearchEngineResponse> Post(
        string path,
        byte[] body,
        string operation,
        bool readOnly,
        bool allowNotFound,
        string mediaType,
        CancellationToken ct) =>
        Send(HttpMethod.Post, path, body, mediaType, operation, readOnly, allowNotFound,
            allowBadRequest: false, ct);

    public Task<SearchEngineResponse> Delete(
        string path,
        string operation,
        bool allowNotFound,
        CancellationToken ct) =>
        Send(HttpMethod.Delete, path, null, null, operation, readOnly: false, allowNotFound,
            allowBadRequest: false, ct);

    public async Task Probe(CancellationToken ct)
    {
        using var response = await Get(_dialect.HealthPath, "readiness probe", allowNotFound: false, ct)
            .ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _http.Dispose();
    }

    private async Task<SearchEngineResponse> Send(
        HttpMethod method,
        string path,
        byte[]? body,
        string? mediaType,
        string operation,
        bool readOnly,
        bool allowNotFound,
        bool allowBadRequest,
        CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ct.ThrowIfCancellationRequested();
        for (var attempt = 1; ; attempt++)
        {
            using var request = new HttpRequestMessage(method, path.TrimStart('/'));
            if (body is not null)
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue(mediaType!);
            }
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            var accepted = response.IsSuccessStatusCode ||
                (allowNotFound && response.StatusCode == HttpStatusCode.NotFound) ||
                (allowBadRequest && response.StatusCode == HttpStatusCode.BadRequest);
            if (!accepted && readOnly && attempt < _dialect.MaxAttempts &&
                IsTransient(response.StatusCode))
            {
                await Task.Delay(_dialect.RetryDelayMilliseconds * attempt, ct)
                    .ConfigureAwait(false);
                continue;
            }
            if (!accepted)
                throw new HttpRequestException(
                    $"{_dialect.DisplayName} {operation} failed with HTTP {(int)response.StatusCode} ({response.StatusCode}).",
                    null,
                    response.StatusCode);
            if (response.StatusCode == HttpStatusCode.NotFound || response.Content.Headers.ContentLength == 0)
                return new SearchEngineResponse(response.StatusCode, null);
            await response.Content.LoadIntoBufferAsync(_maxResponseBytes, ct).ConfigureAwait(false);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            return bytes.Length == 0
                ? new SearchEngineResponse(response.StatusCode, null)
                : new SearchEngineResponse(response.StatusCode, JsonDocument.Parse(bytes));
        }
    }

    private static bool IsTransient(HttpStatusCode status) => status is
        HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or
        HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
}

/// <summary>Buffered HTTP status and parsed JSON response body from a search engine.</summary>
public sealed record SearchEngineResponse(HttpStatusCode StatusCode, JsonDocument? Document) : IDisposable
{
    public bool IsNotFound => StatusCode == HttpStatusCode.NotFound;
    public bool IsBadRequest => StatusCode == HttpStatusCode.BadRequest;
    public void Dispose() => Document?.Dispose();
}
