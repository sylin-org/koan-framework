using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Connector.CouchDb.Infrastructure;

namespace Koan.Data.Connector.CouchDb.Runtime;

/// <summary>
/// One HTTP client per server endpoint, owned by the host and released with it. CouchDB speaks plain
/// JSON over HTTP, so this is the whole driver: authentication, the document and Mango endpoints, and
/// status-code translation. Transport failures surface as-is; CouchDB's own error payloads surface as
/// <see cref="CouchDbException"/> carrying the store's error and reason verbatim.
/// </summary>
internal sealed class CouchDbClient : IDisposable
{
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public CouchDbClient(string endpoint, string? userId, string? password)
    {
        var uri = NormalizeEndpoint(endpoint);
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            MaxConnectionsPerServer = 64
        };
        _http = new HttpClient(handler) { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(30) };
        if (!string.IsNullOrWhiteSpace(userId))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{userId}:{password}")));
    }

    internal CouchDbClient(
        string endpoint,
        HttpMessageHandler handler,
        string? userId = null,
        string? password = null,
        bool disposeHandler = false)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var uri = NormalizeEndpoint(endpoint);
        _http = new HttpClient(handler, disposeHandler) { BaseAddress = uri, Timeout = TimeSpan.FromSeconds(30) };
        if (!string.IsNullOrWhiteSpace(userId))
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
                "Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{userId}:{password}")));
    }

    internal static Uri NormalizeEndpoint(string endpoint)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(endpoint);
        // `auto` means discover; it reaches here only when discovery found no CouchDB answering.
        if (endpoint.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "CouchDB 'auto' discovered no server answering at its candidates (including localhost:5984). " +
                "Start CouchDB where discovery looks, or configure ConnectionStrings:CouchDb or Koan:Data:CouchDb:Endpoint.");
        return CouchDbEndpoint.Parse(endpoint).HttpEndpoint;
    }

    // ---- server ----

    public async Task<bool> Ping(CancellationToken ct)
    {
        using var response = await _http.GetAsync("_up", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    // ---- databases ----

    public async Task<bool> DatabaseExists(string database, CancellationToken ct)
    {
        using var response = await _http.GetAsync(Encode(database), HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        return response.StatusCode == System.Net.HttpStatusCode.OK;
    }

    public async Task CreateDatabase(string database, CancellationToken ct)
    {
        using var response = await _http.PutAsync(Encode(database), content: null, ct).ConfigureAwait(false);
        if (response.StatusCode != System.Net.HttpStatusCode.Created && response.StatusCode != System.Net.HttpStatusCode.PreconditionFailed)
            throw await Error(response, $"creating database '{database}'", ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<string>> ListDatabases(CancellationToken ct)
    {
        using var response = await _http.GetAsync("_all_dbs", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return await Read<string[]>(response, ct).ConfigureAwait(false) ?? [];
    }

    // ---- documents ----

    public async Task<(bool Found, JsonObject? Document)> GetDocument(string database, string id, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            $"{Encode(database)}/{Encode(id)}", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return (false, null);
        if (!response.IsSuccessStatusCode)
            throw await Error(response, $"reading '{database}/{id}'", ct).ConfigureAwait(false);
        return (true, await Read<JsonObject>(response, ct).ConfigureAwait(false));
    }

    /// <summary>PUT with a revision: an update race surfaces as 409, which the caller classifies.</summary>
    public async Task<(string Id, string Rev)> PutDocument(
        string database, string id, JsonObject document, string? rev, CancellationToken ct)
    {
        document[Constants.Storage.Identity] = id;
        if (rev is not null) document[Constants.Storage.Rev] = rev;
        using var response = await _http.PutAsync(
            $"{Encode(database)}/{Encode(id)}", Json(document), ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw await Error(response, $"writing '{database}/{id}'", ct).ConfigureAwait(false);
        var payload = await Read<JsonObject>(response, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"CouchDB returned no body for the write of '{database}/{id}'.");
        return (payload["id"]?.GetValue<string>() ?? id, payload["rev"]?.GetValue<string>()
            ?? throw new InvalidOperationException($"CouchDB returned no revision for the write of '{database}/{id}'."));
    }

    public async Task<bool> DeleteDocument(string database, string id, string rev, CancellationToken ct)
    {
        using var response = await _http.DeleteAsync($"{Encode(database)}/{Encode(id)}?rev={Uri.EscapeDataString(rev)}", ct).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return false;
        if (!response.IsSuccessStatusCode)
            throw await Error(response, $"deleting '{database}/{id}'", ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The keyed batch read: rows come back in key order with a null document per missing key.
    /// </summary>
    public async Task<(string Id, JsonObject? Doc, string? Rev)[]> GetDocuments(
        string database, IReadOnlyList<string> keys, CancellationToken ct)
    {
        using var response = await _http.PostAsync(
            $"{Encode(database)}/_all_docs?include_docs=true",
            Json(new JsonObject { ["keys"] = new JsonArray(keys.Select(static k => (JsonNode?)JsonValue.Create(k)).ToArray()) }), ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw await Error(response, $"batch-reading '{database}'", ct).ConfigureAwait(false);
        var payload = await Read<JsonObject>(response, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"CouchDB returned no body for the batch read of '{database}'.");
        return payload["rows"]?.AsArray().OfType<JsonObject>()
            .Select(row => (
                row["id"]?.GetValue<string>() ?? row["key"]?.GetValue<string>() ?? string.Empty,
                row["doc"] as JsonObject,
                row["value"]?["rev"]?.GetValue<string>()))
            .ToArray() ?? [];
    }

    public async Task<IReadOnlyList<(string Id, string Rev)>> AllRevisions(string database, CancellationToken ct)
    {
        using var response = await _http.GetAsync(
            $"{Encode(database)}/_all_docs", HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw await Error(response, $"listing '{database}'", ct).ConfigureAwait(false);
        var payload = await Read<JsonObject>(response, ct).ConfigureAwait(false);
        return payload?["rows"]?.AsArray().OfType<JsonObject>()
            .Select(row => (
                row["id"]?.GetValue<string>() ?? string.Empty,
                row["value"]?["rev"]?.GetValue<string>() ?? string.Empty))
            .ToArray() ?? [];
    }

    /// <summary>Per-document writes; CouchDB commits each independently, so this is not an atomic batch.</summary>
    public async Task<IReadOnlyList<JsonObject>> BulkDocs(string database, IReadOnlyList<JsonObject> docs, CancellationToken ct)
    {
        using var response = await _http.PostAsync(
            $"{Encode(database)}/_bulk_docs",
            Json(new JsonObject { ["docs"] = new JsonArray(docs.Select(static d => (JsonNode?)(d.Parent is null ? d : d.DeepClone())).ToArray()) }),
            ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw await Error(response, $"bulk-writing '{database}'", ct).ConfigureAwait(false);
        var payload = await Read<JsonArray>(response, ct).ConfigureAwait(false);
        return payload?.OfType<JsonObject>().ToArray() ?? [];
    }

    /// <summary>Mango find; the caller applies limit and skip only when the page is provider-handled.</summary>
    public async Task<IReadOnlyList<JsonObject>> Find(
        string database, JsonObject selector, IReadOnlyList<JsonObject>? sort, int? limit, int? skip, IReadOnlyList<string>? fields, CancellationToken ct)
    {
        var request = new JsonObject { ["selector"] = selector.Parent is null ? selector : selector.DeepClone() };
        if (sort is { Count: > 0 })
            request["sort"] = new JsonArray(sort.Select(static s => (JsonNode?)(s.Parent is null ? s : s.DeepClone())).ToArray());
        if (limit is { } l) request["limit"] = l;
        if (skip is { } s) request["skip"] = s;
        if (fields is not null)
            request["fields"] = new JsonArray(fields.Select(static f => (JsonNode?)JsonValue.Create(f)).ToArray());
        using var response = await _http.PostAsync(
            $"{Encode(database)}/_find", Json(request), ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw await Error(response, $"finding in '{database}'", ct).ConfigureAwait(false);
        var payload = await Read<JsonObject>(response, ct).ConfigureAwait(false);
        return payload?["docs"]?.AsArray().OfType<JsonObject>().ToArray() ?? [];
    }

    // ---- plumbing ----

    private static StringContent Json(JsonNode token) =>
        new(token.ToJsonString(), System.Text.Encoding.UTF8, "application/json");

    private static string Encode(string segment) => Uri.EscapeDataString(segment);

    private static async Task<T?> Read<T>(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions, ct).ConfigureAwait(false);
    }

    private static async Task<CouchDbException> Error(HttpResponseMessage response, string operation, CancellationToken ct)
    {
        string error = response.StatusCode.ToString();
        string reason = string.Empty;
        try
        {
            var payload = JsonNode.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false)) as JsonObject;
            error = payload?["error"]?.GetValue<string>() ?? error;
            reason = payload?["reason"]?.GetValue<string>() ?? string.Empty;
        }
        catch { /* a non-JSON error body still carries the status code */ }
        return new CouchDbException(operation, (int)response.StatusCode, error, reason);
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>The store's own error/reason pair, verbatim, with the status code and the operation that failed.</summary>
internal sealed class CouchDbException(string operation, int status, string error, string reason)
    : InvalidOperationException($"CouchDB failed {operation}: HTTP {status} {error}{(string.IsNullOrEmpty(reason) ? string.Empty : $" — {reason}")}.")
{
    public string Operation { get; } = operation;
    public int Status { get; } = status;
    public string Error { get; } = error;
    public string Reason { get; } = reason;
}
