using System.Net;
using System.Net.Http.Headers;
using System.Net.Mime;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Security;
using Koan.Data.Core;
using Koan.Data.Core.Polymorphism;

namespace Koan.Data.Connector.CouchDb.Runtime;

internal static class CouchDbDocumentSerialization
{
    internal static readonly JsonSerializerOptions Options =
        EntityJsonSerialization.CreateOptions(ComparableScalarEncoding.JsonConverters());
}

internal sealed class CouchDbClient(Func<AdapterHttp> getHttp, string? userId, Func<Secret?> getPassword)
{
    private static readonly MediaTypeHeaderValue JsonMediaType =
        new(MediaTypeNames.Application.Json) { CharSet = Encoding.UTF8.WebName };

    internal static readonly FailureMap Failures = new FailureMap(
            ("401", AdapterFailureKind.Unauthenticated),
            ("403", AdapterFailureKind.Forbidden),
            ("404", AdapterFailureKind.NotFound),
            ("408", AdapterFailureKind.Timeout),
            ("409", AdapterFailureKind.Conflict),
            ("412", AdapterFailureKind.Conflict),
            ("422", AdapterFailureKind.InvalidRequest),
            ("400", AdapterFailureKind.InvalidRequest),
            ("429", AdapterFailureKind.RateLimited),
            ("500", AdapterFailureKind.Transient),
            ("502", AdapterFailureKind.Transient),
            ("503", AdapterFailureKind.Overloaded),
            ("504", AdapterFailureKind.Timeout),
            ("unauthorized", AdapterFailureKind.Unauthenticated),
            ("forbidden", AdapterFailureKind.Forbidden),
            ("not_found", AdapterFailureKind.NotFound),
            ("conflict", AdapterFailureKind.Conflict),
            ("file_exists", AdapterFailureKind.Conflict),
            ("bad_request", AdapterFailureKind.InvalidRequest),
            ("query_parse_error", AdapterFailureKind.InvalidRequest))
        .For<HttpRequestException>(AdapterFailureKind.Unreachable)
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.Misconfigured), AdapterFailureKind.InvalidRequest),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.Unreachable));

    internal static readonly HttpProfile HttpProfile = new()
    {
        Timeout = TimeSpan.FromSeconds(Infrastructure.Constants.Storage.RequestTimeoutSeconds),
        SecretHeaders = ["Authorization"],
        Failures = Failures,
        ReadCodes = ReadErrorCodes
    };

    private Uri BaseUri => EnsureTrailingSlash(getHttp().Route);

    internal static IEnumerable<string> ReadErrorCodes(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) yield break;
        JsonNode? parsed;
        try { parsed = JsonNode.Parse(body); }
        catch (JsonException) { yield break; }

        if (parsed is JsonObject obj && obj["error"]?.GetValue<string>() is { Length: > 0 } code)
            yield return code;
    }

    internal static async ValueTask ProbeUp(
        AdapterHttp http,
        Uri baseUri,
        string? userId,
        Secret? password,
        CancellationToken ct)
    {
        var root = EnsureTrailingSlash(baseUri);
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(root, "_up"));
        AttachAuthorization(request, userId, password);
        using var response = await http.Send(request, RetryScope.Never, neverCapture: true, ct: ct)
            .ConfigureAwait(false);
    }

    public async Task<bool> DatabaseExists(string db, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, DatabaseUri(db));
        try
        {
            using var response = await Send(request, RetryScope.Safe, neverCapture: true, ct).ConfigureAwait(false);
            return true;
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return false;
        }
    }

    public async Task EnsureDatabase(string db, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, DatabaseUri(db));
        try
        {
            using var response = await Send(request, RetryScope.Safe, neverCapture: false, ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.Conflict)
        {
            // CouchDB returns 412 file_exists when the database already exists.
        }
    }

    public async Task DeleteDatabase(string db, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Delete, DatabaseUri(db));
        try
        {
            using var response = await Send(request, RetryScope.Never, neverCapture: false, ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
        }
    }

    public async Task<(JsonObject Doc, string Rev)?> Get(string db, string id, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, DocumentUri(db, id));
        try
        {
            using var response = await Send(request, RetryScope.Safe, neverCapture: false, ct).ConfigureAwait(false);
            var obj = await ReadJsonObject(response, ct).ConfigureAwait(false);
            if (obj is null) return null;
            var rev = obj[Infrastructure.Constants.Storage.Rev]?.GetValue<string>() ?? string.Empty;
            return (obj, rev);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return null;
        }
    }

    public async Task<(bool Applied, string? Rev)> Put(
        string db,
        string id,
        JsonObject doc,
        string? rev,
        CancellationToken ct)
    {
        var payload = doc.DeepClone().AsObject();
        payload[Infrastructure.Constants.Storage.Identity] = id;
        if (string.IsNullOrEmpty(rev))
            payload.Remove(Infrastructure.Constants.Storage.Rev);
        else
            payload[Infrastructure.Constants.Storage.Rev] = rev;

        using var request = new HttpRequestMessage(HttpMethod.Put, DocumentUri(db, id))
        {
            Content = JsonContent(payload)
        };
        try
        {
            using var response = await Send(request, RetryScope.Never, neverCapture: false, ct).ConfigureAwait(false);
            var body = await ReadJsonObject(response, ct).ConfigureAwait(false);
            var newRev = body?["rev"]?.GetValue<string>();
            return (true, newRev);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.Conflict)
        {
            return (false, null);
        }
    }

    public async Task<bool> Delete(string db, string id, string rev, CancellationToken ct)
    {
        var uri = new Uri($"{DocumentUri(db, id)}?rev={Uri.EscapeDataString(rev)}");
        using var request = new HttpRequestMessage(HttpMethod.Delete, uri);
        try
        {
            using var response = await Send(request, RetryScope.Never, neverCapture: false, ct).ConfigureAwait(false);
            return true;
        }
        catch (AdapterFailureException ex) when (ex.Kind is AdapterFailureKind.NotFound or AdapterFailureKind.Conflict)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<CouchDbAllDocsRow>> AllDocsByKeys(
        string db,
        IReadOnlyList<string> keys,
        bool includeDocs,
        CancellationToken ct)
    {
        if (keys.Count == 0) return [];
        var results = new List<CouchDbAllDocsRow>(keys.Count);
        var chunkSize = Infrastructure.Constants.Storage.BulkChunkSize;

        for (var offset = 0; offset < keys.Count; offset += chunkSize)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(chunkSize, keys.Count - offset);
            var keyArray = new JsonArray();
            for (var i = 0; i < count; i++)
                keyArray.Add(JsonValue.Create(keys[offset + i]));

            var bodyObj = new JsonObject { ["keys"] = keyArray };
            var uri = new Uri($"{DatabaseUri(db)}/_all_docs{(includeDocs ? "?include_docs=true" : string.Empty)}");
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = JsonContent(bodyObj)
            };

            JsonObject? payload;
            try
            {
                using var response = await Send(request, RetryScope.Safe, neverCapture: false, ct).ConfigureAwait(false);
                payload = await ReadJsonObject(response, ct).ConfigureAwait(false);
            }
            catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
            {
                return [];
            }

            if (payload?["rows"] is not JsonArray rows) continue;
            foreach (var rowNode in rows)
            {
                if (rowNode is not JsonObject row) continue;
                var id = row["id"]?.GetValue<string>();
                if (string.IsNullOrEmpty(id)) continue;
                if (row["error"] is not null) continue;
                if (row["value"]?["deleted"]?.GetValue<bool>() == true) continue;
                var rev = row["value"]?["rev"]?.GetValue<string>();
                var doc = row["doc"] as JsonObject;
                results.Add(new CouchDbAllDocsRow(id, rev, doc));
            }
        }

        return results;
    }

    public async IAsyncEnumerable<CouchDbAllDocsRow> ScanAllDocs(
        string db,
        bool includeDocs,
        int? limit = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        var pageSize = Infrastructure.Constants.Storage.FindPageSize;
        string? startKey = null;
        var emitted = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = limit.HasValue ? Math.Max(0, limit.Value - emitted) : pageSize;
            if (limit.HasValue && remaining == 0) yield break;
            var take = Math.Min(pageSize, remaining);

            var sb = new StringBuilder($"{DatabaseUri(db)}/_all_docs?limit={take}");
            if (includeDocs) sb.Append("&include_docs=true");
            if (startKey is not null)
            {
                sb.Append("&startkey=").Append(Uri.EscapeDataString(JsonValue.Create(startKey)!.ToJsonString()));
                sb.Append("&skip=1");
            }

            JsonObject? payload;
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(sb.ToString()));
            try
            {
                using var response = await Send(request, RetryScope.Safe, neverCapture: false, ct).ConfigureAwait(false);
                payload = await ReadJsonObject(response, ct).ConfigureAwait(false);
            }
            catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
            {
                yield break;
            }

            if (payload?["rows"] is not JsonArray rows || rows.Count == 0)
                yield break;

            string? lastKey = null;
            foreach (var rowNode in rows)
            {
                if (rowNode is not JsonObject row) continue;
                var id = row["id"]?.GetValue<string>();
                if (string.IsNullOrEmpty(id)) continue;
                lastKey = id;
                if (id.StartsWith("_design/", StringComparison.Ordinal)) continue;
                var rev = row["value"]?["rev"]?.GetValue<string>();
                var doc = row["doc"] as JsonObject;
                yield return new CouchDbAllDocsRow(id, rev, doc);
                emitted++;
                if (limit.HasValue && emitted >= limit.Value)
                    yield break;
            }

            if (rows.Count < take || lastKey is null || string.Equals(lastKey, startKey, StringComparison.Ordinal))
                yield break;

            startKey = lastKey;
        }
    }

    public async Task<IReadOnlyList<CouchDbBulkItemResult>> BulkDocs(
        string db,
        IReadOnlyList<JsonObject> docs,
        CancellationToken ct)
    {
        if (docs.Count == 0) return [];
        var results = new List<CouchDbBulkItemResult>(docs.Count);
        var chunkSize = Infrastructure.Constants.Storage.BulkChunkSize;

        for (var offset = 0; offset < docs.Count; offset += chunkSize)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(chunkSize, docs.Count - offset);
            var batch = new JsonArray();
            for (var i = 0; i < count; i++)
                batch.Add(docs[offset + i].DeepClone());

            var payload = new JsonObject { ["docs"] = batch };
            var uri = new Uri($"{DatabaseUri(db)}/_bulk_docs");
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = JsonContent(payload)
            };

            using var response = await Send(request, RetryScope.Never, neverCapture: false, ct).ConfigureAwait(false);
            var items = await ReadJsonArray(response, ct).ConfigureAwait(false);
            if (items is null) continue;

            foreach (var node in items)
            {
                if (node is not JsonObject item) continue;
                var id = item["id"]?.GetValue<string>() ?? string.Empty;
                var ok = item["ok"]?.GetValue<bool>() == true;
                var rev = item["rev"]?.GetValue<string>();
                var error = item["error"]?.GetValue<string>();
                results.Add(new CouchDbBulkItemResult(id, ok, rev, error));
            }
        }

        return results;
    }

    public async Task<IReadOnlyList<JsonObject>> FindAll(
        string db,
        JsonNode selector,
        int? limit,
        IReadOnlyList<string>? fields,
        CancellationToken ct)
    {
        var results = new List<JsonObject>();
        string? bookmark = null;
        var pageSize = Infrastructure.Constants.Storage.FindPageSize;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var remaining = limit.HasValue ? Math.Max(0, limit.Value - results.Count) : pageSize;
            if (limit.HasValue && remaining == 0) break;
            var take = Math.Min(pageSize, remaining);

            var query = new JsonObject
            {
                ["selector"] = selector.DeepClone(),
                ["limit"] = take,
                ["execution_stats"] = false
            };

            if (!string.IsNullOrEmpty(bookmark))
                query["bookmark"] = bookmark;

            if (fields is { Count: > 0 })
            {
                var fieldArray = new JsonArray();
                foreach (var field in fields)
                    fieldArray.Add(JsonValue.Create(field));
                query["fields"] = fieldArray;
            }

            var uri = new Uri($"{DatabaseUri(db)}/_find");
            using var request = new HttpRequestMessage(HttpMethod.Post, uri)
            {
                Content = JsonContent(query)
            };

            JsonObject? payload;
            try
            {
                using var response = await Send(request, RetryScope.Safe, neverCapture: false, ct).ConfigureAwait(false);
                payload = await ReadJsonObject(response, ct).ConfigureAwait(false);
            }
            catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
            {
                return results;
            }

            if (payload?["docs"] is not JsonArray docs || docs.Count == 0)
                break;

            foreach (var node in docs)
            {
                if (node is JsonObject doc)
                    results.Add(doc);
            }

            var nextBookmark = payload["bookmark"]?.GetValue<string>();
            if (docs.Count < take ||
                string.IsNullOrEmpty(nextBookmark) ||
                string.Equals(nextBookmark, bookmark, StringComparison.Ordinal))
            {
                break;
            }

            bookmark = nextBookmark;
        }

        return results;
    }

    private Task<HttpResponseMessage> Send(
        HttpRequestMessage request,
        RetryScope retry,
        bool neverCapture,
        CancellationToken ct)
    {
        AttachAuthorization(request, userId, getPassword());
        return getHttp().Send(request, retry, neverCapture: neverCapture, ct: ct);
    }

    private static void AttachAuthorization(HttpRequestMessage request, string? userId, Secret? password)
    {
        if (CouchDbEndpoint.BasicToken(userId, password?.Reveal()) is { } token)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
    }

    private Uri DatabaseUri(string db) => new(BaseUri, Uri.EscapeDataString(db));

    private Uri DocumentUri(string db, string id)
    {
        RequireDocumentId(id);
        return new(BaseUri, $"{Uri.EscapeDataString(db)}/{Uri.EscapeDataString(id)}");
    }

    internal static void RequireDocumentId(string id)
    {
        const string Rule = "A CouchDB document id must be non-empty, must not start with '_' (reserved for _design/, _local/ and other system documents), and must not be or contain a '.' or '..' path segment; choose an id without those forms.";
        if (string.IsNullOrWhiteSpace(id) || id[0] == '_' || id.Split('/').Any(static s => s is "." or ".."))
            throw new ArgumentException($"Document id '{id}' is refused. {Rule}", nameof(id));
    }

    private static Uri EnsureTrailingSlash(Uri uri)
    {
        var text = uri.AbsoluteUri;
        return text.EndsWith('/') ? uri : new Uri(text + "/", UriKind.Absolute);
    }

    private static ByteArrayContent JsonContent(JsonNode node)
    {
        var bytes = Encoding.UTF8.GetBytes(node.ToJsonString(CouchDbDocumentSerialization.Options));
        return new ByteArrayContent(bytes) { Headers = { ContentType = JsonMediaType } };
    }

    private static async Task<JsonObject?> ReadJsonObject(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonNode.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false) as JsonObject;
    }

    private static async Task<JsonArray?> ReadJsonArray(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonNode.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false) as JsonArray;
    }
}

internal readonly record struct CouchDbAllDocsRow(string Id, string? Rev, JsonObject? Doc);

internal readonly record struct CouchDbBulkItemResult(string Id, bool Ok, string? Rev, string? Error);
