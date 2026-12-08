using System.Security.Cryptography;
using System.Text;
using Koan.Communication.Infrastructure;
using Koan.Core;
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
internal sealed class MeshSignature
{
    private const byte FrameVersion = 1;
    private const int MacBytes = 32;

    /// <summary>The bytes a frame adds to an encoded envelope.</summary>
    public const int Overhead = 1 + MacBytes;

    private static readonly KoanMagic DevelopmentKey = new(
        Constants.Mesh.DevelopmentKeyCapability,
        "Every host of the mesh signs with the same published development key, so anyone who can reach the broker can forge an envelope.",
        $"set {Constants.Configuration.MeshKey} to a secret shared by every host of the mesh");

    private readonly Secret? _key;

    private MeshSignature(Secret? key, string source)
    {
        _key = key;
        Source = source;
    }

    /// <summary>Where the key came from: a configuration key, the development key, or none. Never the value.</summary>
    public string Source { get; }

    /// <summary>Whether envelopes are signed.</summary>
    public bool Present => _key is not null;

    /// <summary>
    /// Resolves the mesh key: the configured secret; outside Production, the published development key, with one boot
    /// warning; in Production with no key, none, with one boot warning that authenticated lanes are unavailable.
    /// </summary>
    public static MeshSignature Resolve(IConfiguration? configuration, IHostEnvironment? environment, ILogger logger)
    {
        var resolver = new CredentialResolver()
            .FromOptions(Constants.Configuration.MeshKey, configuration?[Constants.Configuration.MeshKey]);
        if (resolver.TryResolve(configuration, out var configured, out var source) && configured is not null)
            return new MeshSignature(configured, source ?? Constants.Configuration.MeshKey);

        if (KoanEnv.Gate.Allows(DevelopmentKey, environment,
                Configuration.Read(configuration, Koan.Core.Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction, false)))
        {
            logger.LogWarning(
                "Koan Communication signs envelopes with the published development mesh key because {Key} is not set. " +
                "Every host of the mesh shares it; set {Key} to a secret before this mesh leaves a trusted network.",
                Constants.Configuration.MeshKey,
                Constants.Configuration.MeshKey);
            return new MeshSignature(new Secret(Constants.Mesh.DevelopmentKey), Constants.Mesh.DevelopmentKeySource);
        }

        // No warning here: a lane that needs the key degrades its adapter's node, which says so once.
        return new MeshSignature(null, Constants.Mesh.NoKeySource);
    }

    /// <summary>Whether envelopes through an adapter that declares <paramref name="declared"/> are signed.</summary>
    public bool Applies(ContextIngressTrust declared) => Present && declared == ContextIngressTrust.Unverified;

    /// <summary>The trust a delivery through an adapter that declares <paramref name="declared"/> carries.</summary>
    public ContextIngressTrust Lift(ContextIngressTrust declared)
        => Applies(declared) ? ContextIngressTrust.Authenticated : declared;

    /// <summary>Frames <paramref name="envelope"/> with its signature.</summary>
    public ReadOnlyMemory<byte> Seal(ReadOnlyMemory<byte> envelope)
    {
        var frame = new byte[Overhead + envelope.Length];
        frame[0] = FrameVersion;
        envelope.Span.CopyTo(frame.AsSpan(Overhead));
        Mac(envelope.Span, frame.AsSpan(1, MacBytes));
        return frame;
    }

    /// <summary>Opens a frame; false when it is not a frame or its signature does not verify.</summary>
    public bool TryOpen(ReadOnlyMemory<byte> frame, out ReadOnlyMemory<byte> envelope)
    {
        envelope = default;
        if (frame.Length <= Overhead || frame.Span[0] != FrameVersion) return false;

        var body = frame[Overhead..];
        Span<byte> expected = stackalloc byte[MacBytes];
        Mac(body.Span, expected);
        if (!CryptographicOperations.FixedTimeEquals(expected, frame.Span.Slice(1, MacBytes))) return false;

        envelope = body;
        return true;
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
