using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Koan.Core.Security;

/// <summary>
/// A credential from the point it is resolved (ARCH-0151, core layer: the Secrets mandate). It has no text form but
/// its redaction marker, so it cannot reach a log message, an interpolated string, an exception message, a fact, or
/// JSON; equality takes the same time whatever the values; and the value comes out only through
/// <see cref="Reveal"/>, called where the credential is handed to the store.
/// </summary>
/// <remarks>
/// <para>A sealed class rather than a value type. A logging call, string formatting and serializers take their
/// arguments as <see cref="object"/>: a class arrives as itself, so <see cref="ToString"/> is its only text however
/// it is passed, and the value has no public property for a structured logger or a serializer to read (System.Text.Json
/// writes <c>{}</c>). A struct would add a <c>default</c> that looks like a credential and holds none; a missing
/// credential is a null <see cref="Secret"/> instead.</para>
/// <para>Equality compares SHA-256 digests computed once at construction, with
/// <see cref="CryptographicOperations.FixedTimeEquals"/>, so neither the content nor the length of either value
/// shows in the time a comparison takes. To check a presented credential, wrap it: <c>new Secret(presented) ==
/// expected</c>.</para>
/// </remarks>
[DebuggerDisplay(Marker)]
public sealed class Secret : IEquatable<Secret>
{
    /// <summary>The text every rendering of a secret produces.</summary>
    public const string Marker = "[secret]";

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly string _value;

    [DebuggerBrowsable(DebuggerBrowsableState.Never)]
    private readonly byte[] _digest;

    /// <summary>Holds <paramref name="value"/> as a secret.</summary>
    /// <exception cref="ArgumentException"><paramref name="value"/> is null or empty: an absent credential is a null
    /// <see cref="Secret"/>, not an empty one.</exception>
    public Secret(string value)
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        _value = value;
        _digest = SHA256.HashData(MemoryMarshal.AsBytes(value.AsSpan()));
    }

    /// <summary>
    /// The value, for the one place it is handed to the store or provider (a connection option, a header). Keep the
    /// result in a local that does not outlive the call; never log, format, or store it.
    /// </summary>
    public string Reveal() => _value;

    /// <summary>Always <see cref="Marker"/>.</summary>
    public override string ToString() => Marker;

    /// <summary>Whether both hold the same value, compared in fixed time.</summary>
    public bool Equals(Secret? other)
        => other is not null && CryptographicOperations.FixedTimeEquals(_digest, other._digest);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Secret other && Equals(other);

    /// <summary>A hash of the digest, which says nothing usable about the value.</summary>
    public override int GetHashCode() => BitConverter.ToInt32(_digest, 0);

    /// <summary>Whether both are null or hold the same value, compared in fixed time.</summary>
    public static bool operator ==(Secret? left, Secret? right)
        => left is null ? right is null : left.Equals(right);

    /// <summary>Whether they differ.</summary>
    public static bool operator !=(Secret? left, Secret? right) => !(left == right);
}
