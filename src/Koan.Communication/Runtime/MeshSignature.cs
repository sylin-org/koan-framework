using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Koan.Communication.Infrastructure;
using Koan.Core;
using Koan.Core.Concurrency;
using Koan.Core.Context;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.Communication.Runtime;

/// <summary>
/// Envelope signing (messaging layer T5). With a mesh key, every adapter whose transport gives less than
/// <see cref="ContextIngressTrust.Authenticated"/> carries each encoded envelope inside a frame holding its HMAC-SHA256,
/// and ingress verifies it in fixed time: a valid frame is <see cref="ContextIngressTrust.Authenticated"/>, a missing or
/// invalid one is rejected. Without a key nothing is signed, and those adapters stay at the trust they declare.
/// </summary>
/// <remarks>
/// The MAC covers a send time and a unique nonce as well as the envelope, so a captured frame cannot be sent again:
/// ingress refuses a frame whose send time is more than <c>MeshTolerance</c> from the host's clock, and a nonce it has
/// already seen for the same binding inside that window. A frame of the earlier layout, which carries neither, is
/// refused in Production and accepted with one warning elsewhere, so a mesh can be upgraded host by host.
/// </remarks>
internal sealed class MeshSignature
{
    private const byte LegacyFrameVersion = 1;
    private const byte FrameVersion = 2;
    private const int MacBytes = 32;
    private const int SentBytes = 8;
    private const int NonceBytes = 16;
    private const int StampAt = 1 + MacBytes;

    /// <summary>The bytes a frame adds to an encoded envelope.</summary>
    public const int Overhead = StampAt + SentBytes + NonceBytes;

    private static readonly KoanMagic DevelopmentKey = new(
        Constants.Mesh.DevelopmentKeyCapability,
        "Every host of the mesh signs with the same published development key, so anyone who can reach the broker can forge an envelope.",
        $"set {Constants.Configuration.MeshKey} to a secret shared by every host of the mesh");

    private static readonly KoanMagic UnstampedFrames = new(
        Constants.Mesh.UnstampedFramesCapability,
        "A frame without a send time and nonce can be captured and sent again, and nothing at ingress can tell.",
        "upgrade every host of the mesh so each stamps its frames");

    private readonly Secret? _key;
    private readonly TimeProvider _time;
    private readonly TimeSpan _tolerance;
    private readonly IHostEnvironment? _environment;
    private readonly bool _allowMagic;
    private readonly bool _allowUnsigned;
    private readonly ILogger _logger;
    private readonly BoundedMemo<string, bool> _seen;
    private int _unstampedWarned;

    private MeshSignature(
        Secret? key,
        string source,
        TimeProvider time,
        TimeSpan tolerance,
        IHostEnvironment? environment,
        bool allowMagic,
        bool allowUnsigned,
        ILogger logger)
    {
        _key = key;
        Source = source;
        _time = time;
        _tolerance = tolerance;
        _environment = environment;
        _allowMagic = allowMagic;
        _allowUnsigned = allowUnsigned;
        _logger = logger;
        _seen = new BoundedMemo<string, bool>(
            Constants.Mesh.SeenNonceCapacity,
            expireAfter: tolerance + tolerance,
            comparer: StringComparer.Ordinal,
            time: time);
    }

    /// <summary>Where the key came from: a configuration key, the development key, or none. Never the value.</summary>
    public string Source { get; }

    /// <summary>Whether envelopes are signed.</summary>
    public bool Present => _key is not null;

    /// <summary>
    /// Resolves the mesh key: the configured secret; outside Production, the published development key, with one boot
    /// warning; in Production with no key, none, with one boot warning that authenticated lanes are unavailable.
    /// </summary>
    public static MeshSignature Resolve(
        IConfiguration? configuration,
        IHostEnvironment? environment,
        ILogger logger,
        TimeProvider time,
        TimeSpan tolerance)
    {
        var allowMagic = Configuration.Read(
            configuration, Koan.Core.Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction, false);
        var allowUnsigned = Configuration.Read(configuration, Constants.Configuration.AllowUnsignedMesh, false);
        MeshSignature Build(Secret? key, string source)
            => new(key, source, time, tolerance, environment, allowMagic, allowUnsigned, logger);

        var resolver = new CredentialResolver()
            .FromOptions(Constants.Configuration.MeshKey, configuration?[Constants.Configuration.MeshKey]);
        if (resolver.TryResolve(configuration, out var configured, out var source) && configured is not null)
            return Build(configured, source ?? Constants.Configuration.MeshKey);

        if (KoanEnv.Gate.Allows(DevelopmentKey, environment, allowMagic))
        {
            logger.LogWarning(
                "Koan Communication signs envelopes with the published development mesh key because {Key} is not set. " +
                "Every host of the mesh shares it; set {Key} to a secret before this mesh leaves a trusted network.",
                Constants.Configuration.MeshKey,
                Constants.Configuration.MeshKey);
            return Build(new Secret(Constants.Mesh.DevelopmentKey), Constants.Mesh.DevelopmentKeySource);
        }

        // No warning here: a lane that needs the key degrades its adapter's node, which says so once, and a lane that
        // would travel unsigned is refused by RequireKey.
        return Build(null, Constants.Mesh.NoKeySource);
    }

    /// <summary>
    /// With no mesh key, a lane on a cross-process transport (an adapter that gives only
    /// <see cref="ContextIngressTrust.Unverified"/> trust) that carries traffic would travel unsigned. In Production
    /// that refuses the host unless <see cref="Constants.Configuration.AllowUnsignedMesh"/> (or
    /// <c>Koan:AllowMagicInProduction</c>) consents, and then warns once; a host whose lanes are all in-process, or
    /// that has a key, is unaffected. Lower environments always have a key, so they never reach it.
    /// </summary>
    public void RequireKey(IEnumerable<CommunicationRouteDecision> routes)
    {
        if (Present) return;
        var unsigned = routes
            .Where(static route => !route.Unavailable && route.Adapter.Profile.IngressTrust == ContextIngressTrust.Unverified)
            .Select(static route => $"{route.Lane}/{route.Channel} on {route.AdapterId}")
            .ToArray();
        if (unsigned.Length == 0) return;

        KoanEnv.Gate.Enforce(
            new KoanMagic(
                Constants.Mesh.UnsignedMeshCapability,
                $"{string.Join(", ", unsigned)} would travel unsigned, so anyone who can reach the broker can forge or replay an envelope.",
                $"set {Constants.Configuration.MeshKey} to a secret shared by every host of the mesh, or set " +
                $"{Constants.Configuration.AllowUnsignedMesh}=true to accept unsigned envelopes",
                Consent: _allowUnsigned),
            _environment,
            _logger,
            _allowMagic);
    }

    /// <summary>Whether envelopes through an adapter that declares <paramref name="declared"/> are signed.</summary>
    public bool Applies(ContextIngressTrust declared) => Present && declared == ContextIngressTrust.Unverified;

    /// <summary>The trust a delivery through an adapter that declares <paramref name="declared"/> carries.</summary>
    public ContextIngressTrust Lift(ContextIngressTrust declared)
        => Applies(declared) ? ContextIngressTrust.Authenticated : declared;

    /// <summary>Frames <paramref name="envelope"/> with its send time, a fresh nonce and the signature over all three.</summary>
    public ReadOnlyMemory<byte> Seal(ReadOnlyMemory<byte> envelope)
    {
        var frame = new byte[Overhead + envelope.Length];
        frame[0] = FrameVersion;
        BinaryPrimitives.WriteInt64BigEndian(frame.AsSpan(StampAt, SentBytes), _time.GetUtcNow().UtcTicks);
        RandomNumberGenerator.Fill(frame.AsSpan(StampAt + SentBytes, NonceBytes));
        envelope.Span.CopyTo(frame.AsSpan(Overhead));
        Mac(frame.AsSpan(StampAt), frame.AsSpan(1, MacBytes));
        return frame;
    }

    /// <summary>
    /// Opens a frame delivered to <paramref name="binding"/>: refused when it is not a frame, its signature does not
    /// verify, its send time is outside the tolerance, or its nonce was already seen for that binding. One publication
    /// reaches each binding once, so the same frame arriving at several bindings is the broker's fan-out, not a replay.
    /// </summary>
    public MeshOpening Open(ReadOnlyMemory<byte> frame, string binding)
    {
        const string Unverified = "its mesh signature is missing or does not verify";
        if (frame.Length <= StampAt) return MeshOpening.Refuse(Unverified);
        var version = frame.Span[0];
        if (version is not (FrameVersion or LegacyFrameVersion)) return MeshOpening.Refuse(Unverified);

        var covered = frame[StampAt..];
        Span<byte> expected = stackalloc byte[MacBytes];
        Mac(covered.Span, expected);
        if (!CryptographicOperations.FixedTimeEquals(expected, frame.Span.Slice(1, MacBytes)))
            return MeshOpening.Refuse(Unverified);

        if (version == LegacyFrameVersion)
        {
            if (!KoanEnv.Gate.Allows(UnstampedFrames, _environment, _allowMagic))
                return MeshOpening.Refuse(
                    "it carries no send time or nonce, which Production requires; upgrade every host of the mesh");
            if (Interlocked.Exchange(ref _unstampedWarned, 1) == 0)
                _logger.LogWarning(
                    "Koan Communication accepted a signed envelope that carries no send time or nonce, so it cannot be " +
                    "checked for replay. Upgrade every host of the mesh; Production refuses such envelopes.");
            return MeshOpening.Accept(covered, seen: null);
        }

        if (covered.Length <= SentBytes + NonceBytes) return MeshOpening.Refuse(Unverified);
        var ticks = BinaryPrimitives.ReadInt64BigEndian(covered.Span);
        if (ticks < 0 || ticks > DateTime.MaxValue.Ticks) return MeshOpening.Refuse(Unverified);
        var sent = new DateTimeOffset(ticks, TimeSpan.Zero);
        var age = _time.GetUtcNow() - sent;
        if (age > _tolerance || -age > _tolerance)
            return MeshOpening.Refuse($"its send time is more than {_tolerance} from this host's clock");

        var seen = binding + "|" + Convert.ToBase64String(covered.Span.Slice(SentBytes, NonceBytes));
        var first = false;
        _seen.Get(seen, _ =>
        {
            first = true;
            return true;
        });
        return first
            ? MeshOpening.Accept(covered[(SentBytes + NonceBytes)..], seen)
            : MeshOpening.Refuse("its nonce was already seen, so it is a replay");
    }

    /// <summary>
    /// Forgets an opened frame's nonce because its delivery failed and the broker will deliver the same frame again;
    /// a failed delivery is not a replay.
    /// </summary>
    public void Forget(string? seen)
    {
        if (seen is not null) _seen.Forget(seen);
    }

    private void Mac(ReadOnlySpan<byte> data, Span<byte> destination)
    {
        var key = Encoding.UTF8.GetBytes(_key!.Reveal());
        try
        {
            HMACSHA256.HashData(key, data, destination);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }
}
