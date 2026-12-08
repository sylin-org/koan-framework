using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;

namespace Koan.Data.Vector.SearchEngine;

/// <summary>Shared HTTP profile, failure taxonomy, endpoint helpers, and source probe for search-engine vector connectors.</summary>
public static class SearchEngineHttp
{
    private static readonly MediaTypeHeaderValue JsonMediaType = new("application/json");
    private static readonly MediaTypeHeaderValue NdjsonMediaType = new("application/x-ndjson");

    public static readonly FailureMap Failures = new FailureMap(
            ("400", AdapterFailureKind.InvalidRequest),
            ("401", AdapterFailureKind.Unauthenticated),
            ("403", AdapterFailureKind.Forbidden),
            ("404", AdapterFailureKind.NotFound),
            ("408", AdapterFailureKind.Timeout),
            ("409", AdapterFailureKind.Conflict),
            ("413", AdapterFailureKind.InvalidRequest),
            ("415", AdapterFailureKind.InvalidRequest),
            ("422", AdapterFailureKind.InvalidRequest),
            ("429", AdapterFailureKind.RateLimited),
            ("500", AdapterFailureKind.Transient),
            ("502", AdapterFailureKind.Transient),
            ("503", AdapterFailureKind.Overloaded),
            ("504", AdapterFailureKind.Timeout),
            ("resource_already_exists_exception", AdapterFailureKind.Conflict),
            ("version_conflict_engine_exception", AdapterFailureKind.Conflict),
            ("index_not_found_exception", AdapterFailureKind.NotFound),
            ("document_missing_exception", AdapterFailureKind.NotFound),
            ("security_exception", AdapterFailureKind.Unauthenticated),
            ("cluster_block_exception", AdapterFailureKind.Forbidden),
            ("es_rejected_execution_exception", AdapterFailureKind.Overloaded),
            ("circuit_breaking_exception", AdapterFailureKind.Overloaded),
            ("parsing_exception", AdapterFailureKind.InvalidRequest),
            ("mapper_parsing_exception", AdapterFailureKind.InvalidRequest),
            ("illegal_argument_exception", AdapterFailureKind.InvalidRequest),
            ("invalid_alias_name_exception", AdapterFailureKind.InvalidRequest))
        .For<HttpRequestException>(AdapterFailureKind.Unreachable)
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.Unreachable));

    public static HttpProfile CreateProfile(SearchEngineVectorOptions options, string credentialScheme = "ApiKey")
    {
        ArgumentNullException.ThrowIfNull(options);
        return new HttpProfile
        {
            Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds),
            MaxResponseBytes = options.MaxResponseBytes,
            CredentialHeader = "Authorization",
            CredentialScheme = credentialScheme,
            Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["Accept"] = "application/json"
            },
            SecretHeaders = ["Authorization"],
            Failures = Failures,
            ReadCodes = ReadErrorCodes
        };
    }

    public static IEnumerable<string> ReadErrorCodes(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) yield break;
        JsonDocument document;
        try { document = JsonDocument.Parse(body); }
        catch (JsonException) { yield break; }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("error", out var error) ||
                error.ValueKind != JsonValueKind.Object)
            {
                yield break;
            }

            if (error.TryGetProperty("root_cause", out var causes) && causes.ValueKind == JsonValueKind.Array)
            {
                foreach (var cause in causes.EnumerateArray())
                {
                    if (cause.ValueKind == JsonValueKind.Object &&
                        cause.TryGetProperty("type", out var causeType) &&
                        causeType.ValueKind == JsonValueKind.String &&
                        causeType.GetString() is { Length: > 0 } code)
                    {
                        yield return code;
                    }
                }
            }

            if (error.TryGetProperty("type", out var typeProp) &&
                typeProp.ValueKind == JsonValueKind.String &&
                typeProp.GetString() is { Length: > 0 } errorCode)
            {
                yield return errorCode;
            }
        }
    }

    public static bool IsAuto(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), SearchEngineConstants.Automatic, StringComparison.OrdinalIgnoreCase);

    public static Uri NormalizeEndpoint(string? endpoint, string displayName = "Search engine")
    {
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"{displayName} endpoint '{endpoint}' must be an absolute HTTP or HTTPS URI.");
        }

        var builder = new UriBuilder(uri)
        {
            Path = uri.AbsolutePath.TrimEnd('/') + "/",
            Query = string.Empty,
            Fragment = string.Empty
        };
        return builder.Uri;
    }

    public static (CredentialResolver Resolver, string CredentialScheme) BuildCredential(
        string section,
        string? apiKey,
        string? username,
        string? password)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            return (CredentialResolver.Optional.FromOptions($"{section}:ApiKey", apiKey), "ApiKey");
        }

        if (!string.IsNullOrWhiteSpace(username))
        {
            var encoded = Convert.ToBase64String(
                Encoding.UTF8.GetBytes($"{username}:{password ?? string.Empty}"));
            return (CredentialResolver.Optional.FromOptions($"{section}:Password", encoded), "Basic");
        }

        return (CredentialResolver.Optional.FromOptions($"{section}:ApiKey", null), "ApiKey");
    }

    public static HttpRequestMessage JsonRequest(HttpMethod method, string relativePath, byte[]? body)
        => Request(method, relativePath, body, JsonMediaType);

    public static HttpRequestMessage NdjsonRequest(HttpMethod method, string relativePath, byte[] body)
        => Request(method, relativePath, body, NdjsonMediaType);

    private static HttpRequestMessage Request(
        HttpMethod method,
        string relativePath,
        byte[]? body,
        MediaTypeHeaderValue mediaType)
    {
        var request = new HttpRequestMessage(method, relativePath.TrimStart('/'));
        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = mediaType;
        }
        return request;
    }

    internal static async Task<JsonDocument?> ReadJson(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.NotFound || response.Content.Headers.ContentLength == 0)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (stream.CanSeek && stream.Length == 0)
            return null;

        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }
}

internal sealed class SearchEngineSourceProbe(
    IConfiguration configuration,
    TimeProvider time,
    HttpProfile httpProfile,
    CredentialResolver credentialResolver,
    string displayName,
    string section) : IAdapterProbe
{
    private readonly string _correction =
        $"Verify {displayName} is running and reachable, and check {section}:Endpoint and credentials.";

    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        if (SearchEngineHttp.IsAuto(route))
        {
            return ProbeResult.Failed(
                AdapterReason.MissingDependency,
                $"{displayName} endpoint is set to 'auto' and no backing instance was discovered.",
                _correction);
        }

        Uri endpoint;
        try
        {
            endpoint = SearchEngineHttp.NormalizeEndpoint(route, displayName);
        }
        catch (InvalidOperationException ex)
        {
            return ProbeResult.Failed(AdapterReason.Misconfigured, ex.Message, _correction);
        }

        credentialResolver.TryResolve(configuration, out var secret, out _);

        using var http = AdapterHttp.Create(
            httpProfile with { Retry = RetrySchedule.None },
            endpoint,
            secret,
            time);

        try
        {
            using var request = SearchEngineHttp.JsonRequest(HttpMethod.Get, SearchEngineConstants.HealthPath, null);
            using var response = await http.Send(request, RetryScope.Never, neverCapture: true, ct: ct)
                .ConfigureAwait(false);
            return ProbeResult.Reached($"{displayName} answered {SearchEngineConstants.HealthPath}.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{displayName} did not answer {SearchEngineConstants.HealthPath} before the probe timeout.",
                _correction);
        }
        catch (AdapterFailureException ex)
        {
            var reason = ex.Kind switch
            {
                AdapterFailureKind.Unauthenticated or AdapterFailureKind.Forbidden => AdapterReason.Unauthenticated,
                AdapterFailureKind.InvalidRequest => AdapterReason.Misconfigured,
                _ => AdapterReason.Unreachable
            };
            return ProbeResult.Failed(
                reason,
                $"{displayName} health probe failed ({ex.NativeCode ?? ex.Kind.ToString()}).",
                _correction);
        }
    }
}
