using Koan.Core;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Web.Auth.Connector.Atproto.Options;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.Web.Auth.Connector.Atproto.Protocol;

/// <summary>
/// The connector's HTTP, on core's handlers (<see cref="AdapterHttp.Handler(HttpProfile, TimeProvider)"/>): every
/// destination is user-directed — no redirect, no proxy, public addresses alone (<see cref="HttpProfile.UserDirected"/>)
/// — except an exact <see cref="AtprotoOptions.DevelopmentAllowedOrigins"/> origin in Development, which the developer
/// configured and which goes through the ordinary handler, sent to <see cref="AtprotoOptions.DevelopmentConnectHost"/>
/// when one is set. Every destination is https on the default port unless it is such an origin. Protocol documents
/// the connector reads itself — discovery, identity, the pushed request, tokens, revocation — are bounded by
/// <see cref="AtprotoOptions.MaximumProtocolResponseBytes"/>; a response sent for a caller streams, within the limit
/// the caller sets. No call is retried: a refresh rotates its token as the provider answers.
/// </summary>
public sealed class AtprotoHttp : IDisposable
{
    private readonly AtprotoOptions options;
    private readonly bool development;
    private readonly HttpClient streaming;

    /// <summary>The bounded, buffered client for protocol documents the connector reads itself.</summary>
    internal HttpClient Client { get; }

    public AtprotoHttp(IOptions<AtprotoOptions> configured, IHostEnvironment environment, TimeProvider? time = null)
    {
        options = configured.Value;
        development = KoanEnv.Gate.DevelopmentOnly(environment);
        time ??= TimeProvider.System;
        var timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
        var profile = new HttpProfile
        {
            Timeout = timeout,
            Retry = RetrySchedule.None,
            SecretHeaders = ["DPoP"],
            SecretQueryKeys = ["code", "code_verifier", "client_assertion", "refresh_token", "token"],
        };
        Client = new HttpClient(Route(profile with { MaxResponseBytes = options.MaximumProtocolResponseBytes }, time))
            { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = options.MaximumProtocolResponseBytes };
        streaming = new HttpClient(Route(profile, time)) { Timeout = Timeout.InfiniteTimeSpan };
    }

    internal bool DevelopmentOrigin(Uri uri) => development && options.DevelopmentAllowedOrigins.Contains(uri.GetLeftPart(UriPartial.Authority), StringComparer.Ordinal);
    internal string ConnectionHost(Uri uri) => DevelopmentOrigin(uri) && options.DevelopmentConnectHost is { } host ? host : uri.Host;

    internal void Validate(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.UserInfo.Length > 0 || uri.Fragment.Length > 0 ||
            (uri.Scheme != "https" && !DevelopmentOrigin(uri))) throw new InvalidOperationException("Unsafe AT Protocol destination.");
        if (!DevelopmentOrigin(uri) && (uri.Scheme != "https" || !uri.IsDefaultPort))
            throw new InvalidOperationException("Public AT Protocol discovery requires HTTPS on the default port.");
    }

    public void Dispose()
    {
        Client.Dispose();
        streaming.Dispose();
    }

    private Routed Route(HttpProfile profile, TimeProvider time) => new(this,
        AdapterHttp.Handler(profile with { UserDirected = true }, time),
        development ? new ConnectHost(this, AdapterHttp.Handler(profile, time)) : null);

    /// <summary>
    /// Send a caller-owned protocol request through the same destination guards. The response is returned once
    /// its headers arrive, within the request timeout, and its body streams as the caller reads it: no more than
    /// <paramref name="maximumResponseBytes"/> of it, or all of it when that is null, for a caller that streams. A body
    /// the response declares longer than the limit is refused before it is read, and one that runs past it fails the
    /// read that crosses it. The caller owns authentication context and response disposal.
    /// </summary>
    /// <exception cref="HttpRequestException">The response declares a body longer than <paramref name="maximumResponseBytes"/>.</exception>
    public async Task<HttpResponseMessage> Send(HttpRequestMessage request, long? maximumResponseBytes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (maximumResponseBytes is < 0) throw new ArgumentOutOfRangeException(nameof(maximumResponseBytes), "A response limit is zero or more bytes.");
        var response = await streaming.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (maximumResponseBytes is not { } limit) return response;
        try
        {
            if (response.Content.Headers.ContentLength is { } declared && declared > limit)
                throw new HttpRequestException($"The AT Protocol response declares {declared} bytes, more than the {limit} the caller reads.");
            var body = await response.Content.ReadAsStreamAsync(ct);
            var bounded = new StreamContent(new BoundedStream(body, limit));
            foreach (var header in response.Content.Headers) bounded.Headers.TryAddWithoutValidation(header.Key, header.Value);
            response.Content = bounded;
            return response;
        }
        catch { response.Dispose(); throw; }
    }

    /// <summary>A protocol document the connector reads itself, bounded and buffered like discovery.</summary>
    internal Task<HttpResponseMessage> Fetch(HttpRequestMessage request, CancellationToken ct) => Client.SendAsync(request, ct);

    /// <summary>
    /// Each request after <see cref="Validate"/>, by its exact origin: an allowed development origin through the ordinary
    /// handler, every other one through the user-directed one.
    /// </summary>
    private sealed class Routed(AtprotoHttp owner, HttpMessageHandler userDirected, HttpMessageHandler? developer) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker publicRoute = new(userDirected);
        private readonly HttpMessageInvoker? developerRoute = developer is null ? null : new(developer);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("Unsafe AT Protocol destination.");
            owner.Validate(uri);
            return (developerRoute is not null && owner.DevelopmentOrigin(uri) ? developerRoute : publicRoute).SendAsync(request, ct);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { publicRoute.Dispose(); developerRoute?.Dispose(); }
            base.Dispose(disposing);
        }
    }

    /// <summary>
    /// A development origin sent to <see cref="AtprotoOptions.DevelopmentConnectHost"/> (a container reaching the host's
    /// PDS): the request's host is the connect host, and its Host header stays the origin's.
    /// </summary>
    private sealed class ConnectHost(AtprotoHttp owner, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            var host = owner.ConnectionHost(uri);
            if (!string.Equals(host, uri.Host, StringComparison.OrdinalIgnoreCase))
            {
                request.Headers.Host = uri.IsDefaultPort ? uri.Host : uri.Authority;
                request.RequestUri = new UriBuilder(uri) { Host = host }.Uri;
            }
            return base.SendAsync(request, ct);
        }
    }

    /// <summary>A response body read no further than its limit: the read that would cross it fails instead.</summary>
    private sealed class BoundedStream(Stream inner, long limit) : Stream
    {
        private long read;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => read; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var count = inner.Read(buffer[..Allowed(buffer.Length)]);
            return Counted(count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await inner.ReadAsync(buffer[..Allowed(buffer.Length)], cancellationToken);
            return Counted(count);
        }

        // One byte past the limit is read when there is one, so a body exactly at the limit is accepted and a longer one is
        // seen. What remains is never negative, since a read past the limit already failed, and it is compared before
        // anything is added to it, so no limit up to long.MaxValue overflows.
        private int Allowed(int requested)
        {
            var remaining = limit - read;
            return remaining >= requested ? requested : (int)remaining + 1;
        }

        private int Counted(int count)
        {
            read += count;
            if (read > limit) throw new IOException($"The AT Protocol response is longer than the {limit} bytes the caller reads.");
            return count;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
