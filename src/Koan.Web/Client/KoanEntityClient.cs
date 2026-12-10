using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Koan.Core.Json;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core.Model;
using Koan.Web.Attributes;

namespace Koan.Web.Client;

/// <summary>Result envelope returned by single-entity operations that surface HTTP status and ETag metadata.</summary>
public sealed class KoanEntityResponse<T>(T? Value, string? ETag, HttpStatusCode StatusCode)
{
    public T? Value { get; } = Value;
    public string? ETag { get; } = ETag;
    public HttpStatusCode StatusCode { get; } = StatusCode;
}

/// <summary>Exception thrown when a Koan endpoint responds with a non-success RFC 9457 Problem Details payload.</summary>
public sealed class KoanProblemException(
    int Status,
    string? Title,
    string? Detail,
    IReadOnlyDictionary<string, string[]>? Errors)
    : Exception(BuildMessage(Status, Title, Detail))
{
    public int Status { get; } = Status;
    public string? Title { get; } = Title;
    public string? Detail { get; } = Detail;
    public IReadOnlyDictionary<string, string[]>? Errors { get; } = Errors;
    public string? Word { get; init; }
    public string? Kind { get; init; }

    private static string BuildMessage(int status, string? title, string? detail)
        => !string.IsNullOrWhiteSpace(detail) ? detail
           : !string.IsNullOrWhiteSpace(title) ? title
           : $"Request failed with HTTP status {status}.";
}

/// <summary>Search hit returned by <see cref="KoanEntityClient{TEntity}.Search"/>.</summary>
public sealed record KoanSearchHit<T>(T Item, double Score, string? Snippet = null);

/// <summary>
/// WEB-0094: typed C# HTTP client for Koan Entity endpoints, supporting CRUD, ETag / <c>If-Match</c>
/// optimistic concurrency, filtered <c>Where</c>, <c>Search</c>, <c>Lifecycle.States</c> transitions,
/// and idempotent <c>[Command]</c> dispatch.
/// </summary>
public class KoanEntityClient<TEntity>
    where TEntity : class
{
    private static readonly JsonSerializerOptions JsonOptions = KoanJson.WireOptions;
    private static readonly Regex RouteParamRegex = new(@"\{([^}:]+)(?::[^}]+)?\}", RegexOptions.Compiled);

    private readonly HttpClient _httpClient;
    private readonly string _route;

    public KoanEntityClient(HttpClient httpClient, string? route = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _httpClient = httpClient;
        _route = NormalizeRoute(string.IsNullOrWhiteSpace(route) ? DefaultRoute() : route);
    }

    public async Task<TEntity?> Get(string id, CancellationToken ct = default)
    {
        var response = await GetWithETag(id, ct).ConfigureAwait(false);
        return response.Value;
    }

    public async Task<KoanEntityResponse<TEntity>> GetWithETag(string id, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{_route}/{Uri.EscapeDataString(id)}");
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new KoanEntityResponse<TEntity>(default, null, HttpStatusCode.NotFound);
        }

        await EnsureSuccess(response, ct).ConfigureAwait(false);
        var entity = await ReadJson<TEntity>(response, ct).ConfigureAwait(false);
        return new KoanEntityResponse<TEntity>(entity, ReadETag(response), response.StatusCode);
    }

    public async Task<IReadOnlyList<TEntity>> All(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _route);
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);

        var raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Array.Empty<TEntity>();
        }

        var node = JsonNode.Parse(raw);
        if (node is JsonObject obj && obj.TryGetPropertyValue("items", out var itemsNode) && itemsNode is not null)
        {
            return itemsNode.Deserialize<List<TEntity>>(JsonOptions) ?? [];
        }

        return JsonSerializer.Deserialize<List<TEntity>>(raw, JsonOptions) ?? [];
    }

    public async Task<IReadOnlyList<TEntity>> Where(string filterJson, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filterJson);
        var filterNode = JsonNode.Parse(filterJson);
        var payload = new JsonObject { ["filter"] = filterNode };

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_route}/query")
        {
            Content = CreateJsonContent(payload.ToJsonString())
        };
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        return await ReadJson<List<TEntity>>(response, ct).ConfigureAwait(false) ?? [];
    }

    public async Task<IReadOnlyList<KoanSearchHit<TEntity>>> Search(string query, int limit = 20, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var url = $"{_route}/search?q={Uri.EscapeDataString(query)}&topK={limit.ToString(CultureInfo.InvariantCulture)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        return await ReadJson<List<KoanSearchHit<TEntity>>>(response, ct).ConfigureAwait(false) ?? [];
    }

    public async Task<KoanEntityResponse<TEntity>> Save(TEntity entity, string? ifMatch = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entity);

        HttpRequestMessage request;
        if (!string.IsNullOrWhiteSpace(ifMatch) && TryGetEntityId(entity, out var id))
        {
            request = new HttpRequestMessage(HttpMethod.Put, $"{_route}/{Uri.EscapeDataString(id)}")
            {
                Content = CreateJsonContent(JsonSerializer.Serialize(entity, JsonOptions))
            };
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }
        else
        {
            request = new HttpRequestMessage(HttpMethod.Post, _route)
            {
                Content = CreateJsonContent(JsonSerializer.Serialize(entity, JsonOptions))
            };
        }

        using (request)
        using (var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false))
        {
            await EnsureSuccess(response, ct).ConfigureAwait(false);
            var saved = await ReadJson<TEntity>(response, ct).ConfigureAwait(false);
            return new KoanEntityResponse<TEntity>(saved, ReadETag(response), response.StatusCode);
        }
    }

    public async Task<KoanEntityResponse<TEntity>> Patch(string id, object delta, string? ifMatch = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(delta);

        var (json, mediaType) = delta switch
        {
            string raw => (raw, "application/json"),
            IEnumerable<PatchOp> ops => (JsonSerializer.Serialize(ops, JsonOptions), "application/json-patch+json"),
            _ => (JsonSerializer.Serialize(delta, delta.GetType(), JsonOptions), "application/json")
        };

        using var request = new HttpRequestMessage(HttpMethod.Patch, $"{_route}/{Uri.EscapeDataString(id)}")
        {
            Content = new StringContent(json, Encoding.UTF8, mediaType)
        };
        if (!string.IsNullOrWhiteSpace(ifMatch))
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        var patched = await ReadJson<TEntity>(response, ct).ConfigureAwait(false);
        return new KoanEntityResponse<TEntity>(patched, ReadETag(response), response.StatusCode);
    }

    public async Task<KoanEntityResponse<TEntity>> Remove(string id, string? ifMatch = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"{_route}/{Uri.EscapeDataString(id)}");
        if (!string.IsNullOrWhiteSpace(ifMatch))
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        var deleted = await ReadJson<TEntity>(response, ct).ConfigureAwait(false);
        return new KoanEntityResponse<TEntity>(deleted, ReadETag(response), response.StatusCode);
    }

    public async Task<KoanEntityResponse<TEntity>> Transition(
        string id,
        string verb,
        object? body = null,
        string? ifMatch = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);

        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"{_route}/{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(verb)}");

        if (body is not null)
        {
            var json = body is string raw ? raw : JsonSerializer.Serialize(body, body.GetType(), JsonOptions);
            request.Content = CreateJsonContent(json);
        }

        if (!string.IsNullOrWhiteSpace(ifMatch))
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);
        var transitioned = await ReadJson<TEntity>(response, ct).ConfigureAwait(false);
        return new KoanEntityResponse<TEntity>(transitioned, ReadETag(response), response.StatusCode);
    }

    public async Task<TResult?> SendCommand<TCommand, TResult>(
        string route,
        TCommand command,
        string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(route);
        ArgumentNullException.ThrowIfNull(command);

        var method = ResolveCommandHttpMethod(typeof(TCommand));
        var resolvedRoute = ResolveCommandRoute(route, command);
        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? Guid.NewGuid().ToString("N") : idempotencyKey;

        using var request = new HttpRequestMessage(method, resolvedRoute)
        {
            Content = CreateJsonContent(JsonSerializer.Serialize(command, JsonOptions))
        };
        request.Headers.TryAddWithoutValidation("Idempotency-Key", key);

        using var response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
        await EnsureSuccess(response, ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NoContent)
        {
            return default;
        }

        return await ReadJson<TResult>(response, ct).ConfigureAwait(false);
    }

    private static HttpMethod ResolveCommandHttpMethod(Type commandType)
    {
        var attr = commandType.GetCustomAttribute<CommandAttribute>(inherit: false);
        return attr?.HttpMethod.ToUpperInvariant() switch
        {
            "PUT" => HttpMethod.Put,
            "PATCH" => HttpMethod.Patch,
            "DELETE" => HttpMethod.Delete,
            _ => HttpMethod.Post
        };
    }

    private static string ResolveCommandRoute<TCommand>(string route, TCommand command)
    {
        var normalized = NormalizeRoute(route);
        if (!normalized.Contains('{', StringComparison.Ordinal))
        {
            return normalized;
        }

        var props = typeof(TCommand).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        return RouteParamRegex.Replace(normalized, match =>
        {
            var paramName = match.Groups[1].Value;
            var prop = props.FirstOrDefault(p => string.Equals(p.Name, paramName, StringComparison.OrdinalIgnoreCase));
            var value = prop?.GetValue(command);
            return value is null
                ? match.Value
                : Uri.EscapeDataString(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
        });
    }

    private static bool TryGetEntityId(TEntity entity, out string id)
    {
        if (EntityDescriptor.TryFor(typeof(TEntity), out var shape)
            && shape.GetId(entity) is { } boxedId
            && EntityDescriptor.FormatKey(boxedId) is { Length: > 0 } formatted)
        {
            id = formatted;
            return true;
        }

        var idProp = typeof(TEntity).GetProperty("Id", BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase);
        if (idProp?.GetValue(entity) is { } raw
            && Convert.ToString(raw, CultureInfo.InvariantCulture) is { Length: > 0 } text)
        {
            id = text;
            return true;
        }

        id = "";
        return false;
    }

    private static string NormalizeRoute(string route)
    {
        var trimmed = route.Trim();
        // A rooted path such as /api/todos is a route under the base address on every platform.
        if (Koan.Core.Http.HttpAddress.IsAbsolute(trimmed))
        {
            return trimmed.TrimEnd('/');
        }
        return trimmed.Trim('/');
    }

    private static string DefaultRoute()
    {
        var kebab = ToKebabCase(typeof(TEntity).Name);
        return $"api/{PluralizeKebab(kebab)}";
    }

    private static string PluralizeKebab(string kebab)
    {
        if (string.IsNullOrEmpty(kebab)) return kebab;
        if (kebab.EndsWith('s') || kebab.EndsWith('x') || kebab.EndsWith("ch", StringComparison.Ordinal) || kebab.EndsWith("sh", StringComparison.Ordinal))
        {
            return kebab + "es";
        }
        if (kebab.Length >= 2 && kebab[^1] == 'y' && !"aeiou".Contains(kebab[^2]))
        {
            return kebab[..^1] + "ies";
        }
        return kebab + "s";
    }

    private static string ToKebabCase(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return value;
        var sb = new StringBuilder(value.Length + 4);
        foreach (var c in value)
        {
            if (char.IsUpper(c) && sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    private static StringContent CreateJsonContent(string json)
        => new(json, Encoding.UTF8, "application/json");

    private static string? ReadETag(HttpResponseMessage response)
    {
        if (response.Headers.ETag is { } etag)
        {
            return etag.ToString();
        }
        return response.Headers.TryGetValues("ETag", out var values) ? values.FirstOrDefault() : null;
    }

    private static async Task<T?> ReadJson<T>(HttpResponseMessage response, CancellationToken ct)
    {
        var raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return default;
        }
        return JsonSerializer.Deserialize<T>(raw, JsonOptions);
    }

    private static async Task EnsureSuccess(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var status = (int)response.StatusCode;
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        string? title = response.ReasonPhrase;
        string? detail = null;
        string? word = null;
        string? kind = null;
        IReadOnlyDictionary<string, string[]>? errors = null;

        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                if (JsonNode.Parse(body) is JsonObject obj)
                {
                    if (obj.TryGetPropertyValue("status", out var sNode) && sNode is JsonValue sVal && sVal.TryGetValue<int>(out var sInt))
                    {
                        status = sInt;
                    }
                    if (obj.TryGetPropertyValue("title", out var tNode) && tNode is JsonValue tVal && tVal.TryGetValue<string>(out var tStr))
                    {
                        title = tStr;
                    }
                    if (obj.TryGetPropertyValue("detail", out var dNode) && dNode is JsonValue dVal && dVal.TryGetValue<string>(out var dStr))
                    {
                        detail = dStr;
                    }
                    if (obj.TryGetPropertyValue("word", out var wNode) && wNode is JsonValue wVal && wVal.TryGetValue<string>(out var wStr))
                    {
                        word = wStr;
                    }
                    if (obj.TryGetPropertyValue("kind", out var kNode) && kNode is JsonValue kVal && kVal.TryGetValue<string>(out var kStr))
                    {
                        kind = kStr;
                    }
                    if (obj.TryGetPropertyValue("errors", out var eNode) && eNode is JsonObject errObj)
                    {
                        var dict = new Dictionary<string, string[]>(StringComparer.Ordinal);
                        foreach (var kv in errObj)
                        {
                            if (kv.Value is JsonArray arr)
                            {
                                dict[kv.Key] = arr
                                    .OfType<JsonValue>()
                                    .Select(static v => v.TryGetValue<string>(out var s) ? s : v.ToJsonString())
                                    .ToArray();
                            }
                        }
                        errors = dict;
                    }
                }
            }
            catch (JsonException)
            {
                detail ??= body;
            }
        }

        throw new KoanProblemException(status, title, detail, errors)
        {
            Word = word,
            Kind = kind
        };
    }
}
