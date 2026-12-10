using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Serialization.Metadata;
using Koan.Core.Failures;
using Koan.Core.Security;

namespace Koan.Core.Http;

/// <summary>
/// The HTTP client an adapter is handed (ARCH-0151, core layer 5.5), already bound to its route, its credential, its
/// timeouts and its redaction by an <see cref="HttpProfile"/>. The adapter states, per call, a path, a body and a
/// <see cref="RetryScope"/>; it never holds the address together with the revealed credential, never builds a client,
/// and never retries.
/// </summary>
/// <remarks>
/// <para>A call that fails surfaces as the profile's family exception (<see cref="HttpProfile.Fail"/>) or an
/// <see cref="AdapterFailureException"/>; a call that succeeds returns its response, which the caller disposes. A
/// <see cref="RetryScope.Safe"/> call is retried on a connection failure, 408, 429, 5xx and 529, as decided by the
/// <see cref="AdapterFailureKind"/> the profile's map gives it, waiting the server's <c>Retry-After</c> (or the wait
/// <see cref="HttpProfile.RetryWait"/> reads from the body) or the profile's
/// <see cref="HttpProfile.Retry"/> schedule on the <see cref="TimeProvider"/>. A response whose success headers arrived is never resent, so a stream is
/// retried only before its headers.</para>
/// <para>One handler and one connection pool serve every route this client reaches: <see cref="At"/> binds another
/// route and holds nothing per route. A successful body is bounded by <see cref="HttpProfile.MaxResponseBytes"/> when the
/// profile declares it, whichever way the call was made. A private CA is trusted only through
/// <see cref="HttpProfile.TrustedRoots"/>.</para>
/// </remarks>
public sealed class AdapterHttp : IDisposable
{
    private static readonly HttpRequestOptionsKey<RetryScope> ScopeKey = new("Koan.Http.RetryScope");
    private static readonly HttpRequestOptionsKey<bool> NeverCaptureKey = new("Koan.Http.NeverCapture");
    private static readonly HttpRequestOptionsKey<int> AttemptsKey = new("Koan.Http.Attempts");

    private const string RetryAfterMilliseconds = "retry-after-ms";
    private const int MaxRetriesLimit = 9;
    private static readonly TimeSpan PooledConnectionLifetime = TimeSpan.FromMinutes(5);
    private static readonly string[] AlwaysSecret = ["Authorization", "Proxy-Authorization", "Cookie"];

    // What a status means when the profile's map does not say. 5xx not listed here is Transient.
    private static readonly FailureMap CoreStatuses = new(
        ("400", AdapterFailureKind.InvalidRequest),
        ("401", AdapterFailureKind.Unauthenticated),
        ("403", AdapterFailureKind.Forbidden),
        ("404", AdapterFailureKind.NotFound),
        ("408", AdapterFailureKind.Timeout),
        ("409", AdapterFailureKind.Conflict),
        ("410", AdapterFailureKind.NotFound),
        ("413", AdapterFailureKind.InvalidRequest),
        ("415", AdapterFailureKind.InvalidRequest),
        ("422", AdapterFailureKind.InvalidRequest),
        ("429", AdapterFailureKind.RateLimited),
        ("502", AdapterFailureKind.Unreachable),
        ("503", AdapterFailureKind.Overloaded),
        ("504", AdapterFailureKind.Timeout),
        ("529", AdapterFailureKind.Overloaded));

    private static readonly IPNetwork[] NonPublicV4 =
    [
        IPNetwork.Parse("0.0.0.0/8"), IPNetwork.Parse("10.0.0.0/8"), IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"), IPNetwork.Parse("169.254.0.0/16"), IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.0.0.0/24"), IPNetwork.Parse("192.0.2.0/24"), IPNetwork.Parse("192.88.99.0/24"),
        IPNetwork.Parse("192.168.0.0/16"), IPNetwork.Parse("198.18.0.0/15"), IPNetwork.Parse("198.51.100.0/24"),
        IPNetwork.Parse("203.0.113.0/24"), IPNetwork.Parse("224.0.0.0/3")
    ];

    private static readonly IPNetwork PublicV6 = IPNetwork.Parse("2000::/3");

    private static readonly IPNetwork[] NonPublicV6 =
    [
        IPNetwork.Parse("2001::/23"), IPNetwork.Parse("2001:db8::/32"), IPNetwork.Parse("2002::/16"),
        IPNetwork.Parse("3fff::/20")
    ];

    private readonly Binding _binding;
    private readonly bool _owner;

    private AdapterHttp(Binding binding, Uri route, bool owner)
    {
        _binding = binding;
        Route = route;
        _owner = owner;
    }

    /// <summary>The route a relative path is resolved against, and the only origin the credential is sent to.</summary>
    public Uri Route { get; }

    /// <summary>The profile this client was built from.</summary>
    public HttpProfile Profile => _binding.Profile;

    /// <summary>Whether a credential was bound. The credential itself is never exposed.</summary>
    public bool HasCredential => _binding.Credential is not null;

    /// <summary>Creates a client bound to <paramref name="route"/> and <paramref name="credential"/>.</summary>
    /// <param name="profile">The timeout, retry, credential, redaction and failure declarations.</param>
    /// <param name="route">The absolute HTTP or HTTPS address a relative path is resolved against.</param>
    /// <param name="credential">The credential, sent in <see cref="HttpProfile.CredentialHeader"/> when the profile names one;
    /// otherwise the adapter's protocol carries it. Null for none.</param>
    /// <param name="time">The clock every wait and every timeout runs on.</param>
    /// <exception cref="ArgumentException">The profile or the route is invalid.</exception>
    public static AdapterHttp Create(HttpProfile profile, Uri route, Secret? credential, TimeProvider time)
        => Create(profile, route, credential, time, transport: null);

    /// <summary>Test seam: <paramref name="transport"/> replaces the socket handler under the retry pipeline.</summary>
    internal static AdapterHttp Create(
        HttpProfile profile,
        Uri route,
        Secret? credential,
        TimeProvider time,
        HttpMessageHandler? transport)
    {
        Validate(profile);
        ArgumentNullException.ThrowIfNull(time);
        var pipeline = new Pipeline(profile, time, transport ?? Sockets(profile));
        var client = new HttpClient(pipeline, disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        var invoker = new HttpMessageInvoker(pipeline, disposeHandler: false);
        return new AdapterHttp(new Binding(profile, credential, time, client, invoker), CheckRoute(route), owner: true);
    }

    /// <summary>
    /// The handler alone, for a framework component that builds its own client (ASP.NET's OpenID Connect and OAuth
    /// handlers): retry by scope and kind, the profile's timeout until the response headers, the response bound and the
    /// user-directed guard. It attaches no credential and throws for no status; the component owns both. Where a node's
    /// profile declares the HTTP profile, take the handler of the node's bound client (<see cref="Handler()"/> on
    /// <c>AdapterNode.Http</c>) instead, so the route and the credential stay bound by the graph.
    /// </summary>
    public static HttpMessageHandler Handler(HttpProfile profile, TimeProvider time)
    {
        Validate(profile);
        ArgumentNullException.ThrowIfNull(time);
        return new Pipeline(profile, time, Sockets(profile));
    }

    /// <summary>
    /// This client's handler, for an SDK or a framework component that builds its own <see cref="HttpClient"/> from the
    /// client a node was bound (<c>AdapterNode.Http</c>): the same retry, timeout until the response headers, response
    /// bound, user-directed guard and connection pool, with a relative request resolved against <see cref="Route"/> and
    /// the credential attached for the route's origin. It throws for no status; the component reads its responses.
    /// Disposing it leaves this client open. It serves while this client does: the graph retires a client when the
    /// node's route or credential changes and disposes it at the next change. The rule for an owner that hands the
    /// handler to an SDK: take it from <c>node.Http</c> at use, and rebuild the SDK client when <c>node.Http</c> is a
    /// different instance than the one it was built from (a reference compare); the node holds no handler of its own.
    /// </summary>
    public HttpMessageHandler Handler() => new Bound(this);

    /// <summary>The same client bound to another route: same profile, credential, handler and connection pool. The
    /// result holds no resource of its own.</summary>
    /// <param name="route">The absolute HTTP or HTTPS address.</param>
    public AdapterHttp At(Uri route) => new(_binding, CheckRoute(route), owner: false);

    /// <summary>
    /// Sends <paramref name="value"/> as JSON, serialized here with <paramref name="type"/> (a source-generated
    /// <c>JsonSerializerContext</c> entry, so the call stays NativeAOT-clean).
    /// </summary>
    /// <param name="method">The HTTP verb.</param>
    /// <param name="path">A path relative to <see cref="Route"/>.</param>
    /// <param name="value">The document.</param>
    /// <param name="type">Its type information.</param>
    /// <param name="retry">The call's retry scope; null takes the default for the verb.</param>
    /// <param name="stream">Return once the headers arrive instead of after the body is buffered.</param>
    /// <param name="neverCapture">Never read a failed response's body: no capture, no body codes.</param>
    /// <param name="ct">Cancels the call.</param>
    public async Task<HttpResponseMessage> Send<T>(
        HttpMethod method,
        string path,
        T value,
        JsonTypeInfo<T> type,
        RetryScope? retry = null,
        bool stream = false,
        bool neverCapture = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.RelativeOrAbsolute))
        {
            Content = JsonContent.Create(value, type)
        };
        return await Send(request, retry, stream, neverCapture, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends <paramref name="request"/>. A relative request URI resolves against <see cref="Route"/>; the credential is
    /// attached when the target is the route's origin.
    /// </summary>
    /// <param name="request">The request; the caller keeps ownership.</param>
    /// <param name="retry">The call's retry scope; null takes the default for the verb.</param>
    /// <param name="stream">Return once the headers arrive instead of after the body is buffered.</param>
    /// <param name="neverCapture">Never read a failed response's body: no capture, no body codes (a signed URL, a
    /// response that echoes what it was sent).</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>The successful response.</returns>
    /// <exception cref="AdapterFailureException">The call failed; the profile's family type when it declares one.</exception>
    public async Task<HttpResponseMessage> Send(
        HttpRequestMessage request,
        RetryScope? retry = null,
        bool stream = false,
        bool neverCapture = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var target = Resolve(request.RequestUri);
        request.RequestUri = target;
        var attachedCredentialHeader = AttachCredential(request, target);

        var scope = retry ?? DefaultScope(request.Method);
        request.Options.Set(ScopeKey, scope);
        request.Options.Set(NeverCaptureKey, neverCapture);

        var profile = _binding.Profile;
        // One deadline bounds the whole call: the send, every retry wait, and the read of a failed body.
        using var deadline = new CancellationTokenSource(profile.Timeout, _binding.Time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        try
        {
            HttpResponseMessage response;
            try
            {
                response = await _binding.Client
                    .SendAsync(request, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, linked.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw Failed(request, scope, AdapterFailureKind.Timeout, status: null, capture: null, nativeCode: null, retryAfter: null);
            }
            catch (AdapterFailureException)
            {
                throw;
            }
            catch (HttpRequestException exception) when (exception.InnerException is AdapterFailureException refused)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(refused);
                throw;
            }
            catch (Exception exception) when (IsConnectionFailure(exception) && !ct.IsCancellationRequested)
            {
                throw Failed(request, scope, AdapterFailureKind.Unreachable, status: null, capture: null, nativeCode: null, retryAfter: null);
            }

            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            using (response)
            {
                string? raw = null;
                if (!neverCapture)
                {
                    try
                    {
                        raw = await ReadBounded(response.Content, linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        throw Failed(request, scope, AdapterFailureKind.Timeout, status: null, capture: null, nativeCode: null, retryAfter: null);
                    }
                }

                var (meaning, code) = Classify(profile, response.StatusCode, raw);
                var secrets = Redactor.SecretsOf(request, SecretHeaders(profile), profile.SecretQueryKeys);
                var capture = Redactor.Redact(raw, secrets, Redactor.CaptureLimit);
                throw Failed(request, scope, meaning, response.StatusCode, capture, code, ReadRetryAfter(response, _binding.Time.GetUtcNow()));
            }
        }
        finally
        {
            if (attachedCredentialHeader is not null) request.Headers.Remove(attachedCredentialHeader);
        }
    }

    /// <summary>Disposes the handler and its connections. A client from <see cref="At"/> owns nothing; disposing it
    /// does nothing.</summary>
    public void Dispose()
    {
        if (_owner)
        {
            _binding.Client.Dispose();
        }
    }

    private Exception Failed(
        HttpRequestMessage request,
        RetryScope scope,
        FailureMeaning meaning,
        HttpStatusCode? status,
        string? capture,
        string? nativeCode,
        TimeSpan? retryAfter)
    {
        var failure = new HttpFailure
        {
            Meaning = meaning,
            Status = status,
            NativeCode = nativeCode ?? (status is { } s ? ((int)s).ToString(CultureInfo.InvariantCulture) : null),
            RetrySafe = scope == RetryScope.Safe && meaning.Kind.IsTransient(),
            RetryAfter = retryAfter,
            Attempts = request.Options.TryGetValue(AttemptsKey, out var attempts) ? attempts : 1,
            Capture = capture
        };
        if (retryAfter is null && capture is not null && BodyWait(_binding.Profile, failure) is { } stated)
        {
            retryAfter = stated;
            failure = failure with { RetryAfter = stated };
        }

        if (_binding.Profile.Fail is { } fail)
        {
            return fail(failure);
        }

        var where = request.RequestUri is { IsAbsoluteUri: true } uri ? uri.GetLeftPart(UriPartial.Path) : Route.GetLeftPart(UriPartial.Path);
        var what = status is { } code ? string.Create(CultureInfo.InvariantCulture, $"HTTP {(int)code}") : meaning.Kind.ToString();
        return new AdapterFailureException(
            meaning,
            failure.NativeCode,
            failure.RetrySafe,
            $"{request.Method} {where} failed ({what}, {meaning.Kind}) after {failure.Attempts} attempt(s).",
            retryAfter);
    }

    private Uri Resolve(Uri? requested)
    {
        if (requested is null)
        {
            return Route;
        }

        if (requested.IsAbsoluteUri)
        {
            return requested;
        }

        var relative = requested.OriginalString;
        return relative.Length == 0
            ? Route
            : new Uri(Route.AbsoluteUri.TrimEnd('/') + "/" + relative.TrimStart('/'), UriKind.Absolute);
    }

    private string? AttachCredential(HttpRequestMessage request, Uri target)
    {
        var profile = _binding.Profile;
        if (Uri.Compare(target, Route, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) != 0)
        {
            return null;
        }

        foreach (var (name, fixedValue) in profile.Headers)
        {
            if (!request.Headers.Contains(name)) request.Headers.TryAddWithoutValidation(name, fixedValue);
        }

        if (_binding.Credential is not { } credential || profile.CredentialHeader is not { } header)
        {
            return null;
        }

        request.Headers.Remove(header);
        var value = profile.CredentialScheme is { Length: > 0 } scheme ? $"{scheme} {credential.Reveal()}" : credential.Reveal();
        request.Headers.TryAddWithoutValidation(header, value);
        return header;
    }

    private static IEnumerable<string> SecretHeaders(HttpProfile profile)
    {
        var headers = AlwaysSecret.Concat(profile.SecretHeaders);
        return profile.CredentialHeader is { } credential ? headers.Append(credential) : headers;
    }

    private static RetryScope DefaultScope(HttpMethod method)
        => method == HttpMethod.Get || method == HttpMethod.Head ? RetryScope.Safe : RetryScope.Never;

    private static bool IsConnectionFailure(Exception exception)
        => exception is HttpRequestException { StatusCode: null } or IOException;

    private static (FailureMeaning Meaning, string? Code) Classify(HttpProfile profile, HttpStatusCode status, string? body)
    {
        if (body is not null && profile.ReadCodes is { } read && profile.Failures is { } map)
        {
            foreach (var code in read(body))
            {
                var meaning = map.Classify(code);
                if (meaning.Kind != AdapterFailureKind.Unknown)
                {
                    return (meaning, code);
                }
            }
        }

        return (ClassifyStatus(profile, status), null);
    }

    private static FailureMeaning ClassifyStatus(HttpProfile profile, HttpStatusCode status)
    {
        var code = (int)status;
        if (profile.Failures?.Classify(code) is { Kind: not AdapterFailureKind.Unknown } declared)
        {
            return declared;
        }

        return MeaningOf(status);
    }

    /// <summary>
    /// What an HTTP status means when an adapter's map does not say: 400, 413, 415 and 422 are
    /// <see cref="AdapterFailureKind.InvalidRequest"/>, 401 <see cref="AdapterFailureKind.Unauthenticated"/>, 403
    /// <see cref="AdapterFailureKind.Forbidden"/>, 404 and 410 <see cref="AdapterFailureKind.NotFound"/>, 408 and 504
    /// <see cref="AdapterFailureKind.Timeout"/>, 409 <see cref="AdapterFailureKind.Conflict"/>, 429
    /// <see cref="AdapterFailureKind.RateLimited"/>, 502 <see cref="AdapterFailureKind.Unreachable"/>, 503 and 529
    /// <see cref="AdapterFailureKind.Overloaded"/>, any other 5xx <see cref="AdapterFailureKind.Transient"/>, and
    /// anything else <see cref="AdapterFailureKind.Unknown"/>.
    /// </summary>
    /// <param name="status">The response status.</param>
    public static FailureMeaning MeaningOf(HttpStatusCode status)
    {
        var code = (int)status;
        var core = CoreStatuses.Classify(code);
        return core.Kind == AdapterFailureKind.Unknown && code is >= 500 and <= 599
            ? AdapterFailureKind.Transient
            : core;
    }

    // The wait the profile reads from a failed body (HttpProfile.RetryWait); null when it reads none or states none.
    private static TimeSpan? BodyWait(HttpProfile profile, HttpFailure failure)
        => profile.RetryWait?.Invoke(failure) is { } wait ? (wait < TimeSpan.Zero ? TimeSpan.Zero : wait) : null;

    private static TimeSpan? ReadRetryAfter(HttpResponseMessage response, DateTimeOffset now)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta)
        {
            return delta < TimeSpan.Zero ? TimeSpan.Zero : delta;
        }

        if (header?.Date is { } date)
        {
            var wait = date - now;
            return wait < TimeSpan.Zero ? TimeSpan.Zero : wait;
        }

        if (response.Headers.TryGetValues(RetryAfterMilliseconds, out var values))
        {
            foreach (var value in values)
            {
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var milliseconds) &&
                    milliseconds >= 0 &&
                    milliseconds < TimeSpan.MaxValue.TotalMilliseconds)
                {
                    return TimeSpan.FromMilliseconds(milliseconds);
                }
            }
        }

        return null;
    }

    /// <summary>At most <see cref="Redactor.CaptureLimit"/> bytes of <paramref name="content"/> as text, or null when
    /// it is empty or unreadable.</summary>
    private static async Task<string?> ReadBounded(HttpContent content, CancellationToken ct)
    {
        var bytes = await ReadBytes(content, Redactor.CaptureLimit, ct).ConfigureAwait(false);
        return bytes is { Length: > 0 } ? Encoding.UTF8.GetString(bytes) : null;
    }

    private static async Task<byte[]?> ReadBytes(HttpContent content, int limit, CancellationToken ct)
    {
        try
        {
            await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var buffer = new byte[limit];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total), ct).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }

                total += read;
            }

            return buffer[..total];
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }

    private static void Validate(HttpProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (profile.Timeout <= TimeSpan.Zero || profile.Timeout == System.Threading.Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentException("An HTTP profile needs a finite, positive Timeout: there is no call without one.", nameof(profile));
        }

        var retry = profile.Retry ?? throw new ArgumentException("An HTTP profile needs a Retry schedule.", nameof(profile));
        if (retry.MaxAttempts is not (>= 0 and <= MaxRetriesLimit))
        {
            throw new ArgumentException(
                $"Retry.MaxAttempts counts retries after the first send and is stated, 0 to {MaxRetriesLimit}; " +
                "RetrySchedule.None turns retry off.", nameof(profile));
        }

        if (retry.FirstDelay < TimeSpan.Zero || retry.MaxDelay < TimeSpan.Zero)
        {
            throw new ArgumentException("Retry.FirstDelay and Retry.MaxDelay are zero or more.", nameof(profile));
        }

        if (profile.MaxResponseBytes is <= 0)
        {
            throw new ArgumentException("MaxResponseBytes is a positive byte count, or null for no bound.", nameof(profile));
        }

        foreach (var (name, value) in profile.Headers ?? throw new ArgumentException("Headers is a set of fixed headers, empty for none.", nameof(profile)))
        {
            if (string.IsNullOrWhiteSpace(name) || value is null)
            {
                throw new ArgumentException("Each fixed header has a name and a value.", nameof(profile));
            }

            if (AlwaysSecret.Contains(name, StringComparer.OrdinalIgnoreCase) ||
                string.Equals(name, profile.CredentialHeader, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"The fixed header '{name}' carries a secret; send the credential through CredentialHeader instead.", nameof(profile));
            }
        }

        if (profile.TrustedRoots is { } roots && string.IsNullOrWhiteSpace(roots))
        {
            throw new ArgumentException("TrustedRoots is the path of a PEM file, or null for system trust alone.", nameof(profile));
        }
    }

    private static Uri CheckRoute(Uri route)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (!route.IsAbsoluteUri || (route.Scheme != Uri.UriSchemeHttp && route.Scheme != Uri.UriSchemeHttps))
        {
            // GetLeftPart is defined for an absolute address only; a relative one is named as what it is.
            var named = route.IsAbsoluteUri ? $"'{route.GetLeftPart(UriPartial.Path)}'" : "a relative address";
            throw new ArgumentException($"A route is an absolute http or https address; {named} is not.", nameof(route));
        }

        return route;
    }

    private static SocketsHttpHandler Sockets(HttpProfile profile)
    {
        var sockets = new SocketsHttpHandler
        {
            PooledConnectionLifetime = PooledConnectionLifetime,
            UseCookies = false
        };

        if (profile.UserDirected)
        {
            sockets.AllowAutoRedirect = false;
            sockets.UseProxy = false;
            sockets.ConnectCallback = ConnectPublic;
        }

        if (profile.TrustedRoots is { } roots)
        {
            sockets.SslOptions.RemoteCertificateValidationCallback = RootTrust.Validation(roots);
        }

        return sockets;
    }

    /// <summary>Resolves the host and connects to the exact address it vetted, refusing any that is not public.</summary>
    private static async ValueTask<Stream> ConnectPublic(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(static address => !IsPublic(address)))
        {
            throw new AdapterFailureException(
                AdapterFailureKind.Forbidden,
                nativeCode: null,
                retrySafe: false,
                $"The user-directed address '{host}' resolves to a non-public or unavailable address; only public addresses are reached.");
        }

        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                if (ct.IsCancellationRequested)
                {
                    throw;
                }
            }
        }

        throw new HttpRequestException($"Unable to connect to the user-directed address '{host}'.");
    }

    private static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return !NonPublicV4.Any(network => network.Contains(address));
        }

        return address.AddressFamily == AddressFamily.InterNetworkV6 &&
               PublicV6.Contains(address) &&
               !NonPublicV6.Any(network => network.Contains(address));
    }

    private static bool IsReplayable(HttpContent? content) => content switch
    {
        null => true,
        ByteArrayContent => true,
        ReadOnlyMemoryContent => true,
        JsonContent => true,
        MultipartContent multipart => multipart.All(IsReplayable),
        _ => false
    };

    private sealed record Binding(HttpProfile Profile, Secret? Credential, TimeProvider Time, HttpClient Client, HttpMessageInvoker Invoker);

    /// <summary>The bound client's handler handed to a component (<see cref="Handler()"/>): resolves, attaches, sends.</summary>
    private sealed class Bound(AdapterHttp owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var target = owner.Resolve(request.RequestUri);
            request.RequestUri = target;
            owner.AttachCredential(request, target);
            return owner._binding.Invoker.SendAsync(request, ct);
        }
    }

    private static AdapterFailureException Oversized(long max) => new(
        AdapterFailureKind.InvalidResponse,
        nativeCode: null,
        retrySafe: false,
        string.Create(CultureInfo.InvariantCulture, $"The response body is larger than the profile's MaxResponseBytes of {max}."));

    /// <summary>A successful response under <see cref="HttpProfile.MaxResponseBytes"/>: refused at once when its declared
    /// length is larger, otherwise its body is read through a counting stream that fails past the bound.</summary>
    private static HttpResponseMessage Bounded(HttpResponseMessage response, long? max)
    {
        if (max is not { } limit) return response;
        var original = response.Content;
        if (original.Headers.ContentLength is { } declared && declared > limit)
        {
            response.Dispose();
            throw Oversized(limit);
        }

        response.Content = new BoundedContent(original, limit);
        return response;
    }

    /// <summary>A body read at most <c>limit</c> bytes deep; its headers are the original's.</summary>
    private sealed class BoundedContent : HttpContent
    {
        private readonly HttpContent _inner;
        private readonly long _limit;

        public BoundedContent(HttpContent inner, long limit)
        {
            _inner = inner;
            _limit = limit;
            foreach (var header in inner.Headers)
            {
                Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            await using var source = await CreateContentReadStreamAsync(cancellationToken).ConfigureAwait(false);
            await source.CopyToAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        protected override Task<Stream> CreateContentReadStreamAsync() => CreateContentReadStreamAsync(CancellationToken.None);

        protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
            => new BoundedStream(await _inner.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), _limit);

        protected override bool TryComputeLength(out long length)
        {
            length = _inner.Headers.ContentLength ?? 0;
            return _inner.Headers.ContentLength is not null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Reads its source and fails once more than <c>limit</c> bytes have come through.</summary>
    private sealed class BoundedStream(Stream source, long limit) : Stream
    {
        private long _read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var maxRead = SliceLimit(buffer.Length);
            return Count(source.Read(buffer[..maxRead]));
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var maxRead = SliceLimit(buffer.Length);
            return Count(await source.ReadAsync(buffer[..maxRead], cancellationToken).ConfigureAwait(false));
        }

        private int SliceLimit(int bufferLength)
        {
            var remaining = limit - _read;
            if (remaining < 0) throw Oversized(limit);
            return remaining >= int.MaxValue ? bufferLength : (int)Math.Min(bufferLength, remaining + 1);
        }

        private int Count(int read)
        {
            _read += read;
            if (_read > limit) throw Oversized(limit);
            return read;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override ValueTask DisposeAsync() => source.DisposeAsync();

        protected override void Dispose(bool disposing)
        {
            if (disposing) source.Dispose();
            base.Dispose(disposing);
        }
    }

    /// <summary>Retry by scope and kind, the timeout until headers, and the attempt count, over the transport.</summary>
    private sealed class Pipeline(HttpProfile profile, TimeProvider time, HttpMessageHandler transport) : DelegatingHandler(transport)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var scope = request.Options.TryGetValue(ScopeKey, out var declared) ? declared : DefaultScope(request.Method);
            var readBody = !(request.Options.TryGetValue(NeverCaptureKey, out var never) && never);
            var retries = scope == RetryScope.Safe && IsReplayable(request.Content);

            using var deadline = new CancellationTokenSource(profile.Timeout, time);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
            var attempt = 1;
            try
            {
                while (true)
                {
                    request.Options.Set(AttemptsKey, attempt);
                    HttpResponseMessage response;
                    try
                    {
                        response = await base.SendAsync(request, linked.Token).ConfigureAwait(false);
                    }
                    catch (HttpRequestException exception) when (exception.InnerException is AdapterFailureException refused)
                    {
                        throw refused;
                    }
                    catch (Exception exception) when (IsConnectionFailure(exception) &&
                                                      !linked.IsCancellationRequested &&
                                                      retries &&
                                                      profile.Retry.Delay(attempt) is not null)
                    {
                        await Wait(profile.Retry.Delay(attempt)!.Value, linked.Token).ConfigureAwait(false);
                        attempt++;
                        continue;
                    }

                    if (response.IsSuccessStatusCode)
                    {
                        return Bounded(response, profile.MaxResponseBytes);
                    }

                    if (!retries || profile.Retry.Delay(attempt) is not { } backoff)
                    {
                        return response;
                    }

                    var transient = ClassifyStatus(profile, response.StatusCode).Kind.IsTransient();
                    string? body = null;
                    var bodyRead = false;
                    if (transient && readBody && profile.ReadCodes is not null)
                    {
                        body = await Replayable(response, linked.Token).ConfigureAwait(false);
                        bodyRead = true;
                        transient = body is null || Classify(profile, response.StatusCode, body).Meaning.Kind.IsTransient();
                    }

                    if (!transient)
                    {
                        return response;
                    }

                    var wait = ReadRetryAfter(response, time.GetUtcNow());
                    if (wait is null && readBody && profile.RetryWait is not null)
                    {
                        if (!bodyRead) body = await Replayable(response, linked.Token).ConfigureAwait(false);
                        if (body is not null)
                        {
                            var secrets = Redactor.SecretsOf(request, SecretHeaders(profile), profile.SecretQueryKeys);
                            wait = BodyWait(profile, new HttpFailure
                            {
                                Meaning = ClassifyStatus(profile, response.StatusCode),
                                Status = response.StatusCode,
                                RetrySafe = true,
                                Attempts = attempt,
                                Capture = Redactor.Redact(body, secrets, Redactor.CaptureLimit)
                            });
                        }
                    }

                    var due = wait ?? backoff;
                    response.Dispose();
                    await Wait(due > profile.Retry.MaxDelay ? profile.Retry.MaxDelay : due, linked.Token).ConfigureAwait(false);
                    attempt++;
                }
            }
            catch (OperationCanceledException exception) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
            {
                throw new TaskCanceledException(
                    $"The call did not complete within the profile's timeout of {profile.Timeout}.",
                    new TimeoutException(exception.Message));
            }
        }

        /// <summary>
        /// A failed response's body, read so the retry decision can look at it (its own codes, a wait it states): read
        /// only when it lies within the capture limit, and then replaced with a replayable copy carrying the same
        /// headers, so whoever reads the response sees what was sent. A body over the limit, empty or unreadable is
        /// null; the response is then discarded by the retry. A read that throws disposes the response.
        /// </summary>
        private static async Task<string?> Replayable(HttpResponseMessage response, CancellationToken ct)
        {
            try
            {
                var original = response.Content;
                if (original.Headers.ContentLength is { } declared && (declared <= 0 || declared > Redactor.CaptureLimit))
                {
                    return null;
                }

                var bytes = await ReadBytes(original, Redactor.CaptureLimit + 1, ct).ConfigureAwait(false);
                if (bytes is not { Length: > 0 } || bytes.Length > Redactor.CaptureLimit)
                {
                    return null;
                }

                var replacement = new ByteArrayContent(bytes);
                foreach (var header in original.Headers)
                {
                    if (!string.Equals(header.Key, "Content-Length", StringComparison.OrdinalIgnoreCase))
                    {
                        replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);
                    }
                }

                response.Content = replacement;
                original.Dispose();
                return Encoding.UTF8.GetString(bytes);
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }

        private Task Wait(TimeSpan wait, CancellationToken ct)
            => wait <= TimeSpan.Zero ? Task.CompletedTask : Task.Delay(wait, time, ct);
    }
}
