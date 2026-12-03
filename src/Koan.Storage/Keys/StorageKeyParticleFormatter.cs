using System;
using System.Text;
using Koan.Core.Naming;

namespace Koan.Storage.Keys;

/// <summary>
/// The <see cref="IParticleFormatter"/> for leading segmentation particles on a blob key. It REJECTS a value that
/// could escape its own prefix (path traversal / cross-scope): a leading dot, a path separator (<c>/</c> or <c>\</c>),
/// <c>..</c>, or a control character. Not <see cref="VerbatimParticleFormatter"/>: isolation must not depend on each
/// provider's per-segment guard. A null/empty value omits the particle (the shared segmentation plan is the
/// fail-closed authority when no required context is available).
/// <para>
/// Every store keys in lower case, so the particle is an injective lower-case form of the value, built per Unicode
/// scalar with the invariant culture: a scalar lower-casing leaves unchanged is emitted as is; an upper-case scalar as
/// <c>!</c> and its lower case; a literal <c>!</c> as <c>!!</c>; and an upper-case scalar whose lower case another
/// scalar shares (the Kelvin sign and <c>K</c> both lower to <c>k</c>) as <c>!~</c> and its six lower-case hex digits.
/// The rule that keeps it a fixed point: the formatter lowers with the same function, over the same unit, as the
/// store's key casing (<see cref="string.ToLowerInvariant()"/>, which lowers per Unicode scalar), so a store's
/// lower-casing leaves every particle unchanged. <c>!</c> is otherwise followed only by a lower-case scalar or
/// <c>!</c>, so the <c>!~</c> escape is unambiguous and two different values never share a particle. Nothing
/// decodes it: the logical key is projected by stripping the particle as built, so no round trip is needed.
/// </para>
/// </summary>
public sealed class StorageKeyParticleFormatter : IParticleFormatter
{
    private const char Mark = '!';
    private const char Scalar = '~';

    public static readonly StorageKeyParticleFormatter Instance = new();
    private StorageKeyParticleFormatter() { }

    public string? Format(string? value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (value[0] == '.' || value.IndexOf('/') >= 0 || value.IndexOf('\\') >= 0 || value.Contains("..", StringComparison.Ordinal))
            throw new InvalidOperationException(
                "A storage segmentation value is not a safe path segment (leading dot, '/', '\\' or '..').");

        var particle = new StringBuilder(value.Length + 4);
        foreach (var rune in value.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
                throw new InvalidOperationException("A storage segmentation value contains a control character.");

            var lower = Rune.ToLowerInvariant(rune);
            if (rune.Value == Mark) particle.Append(Mark).Append(Mark);
            else if (lower == rune) particle.Append(rune.ToString());
            else if (Rune.ToUpperInvariant(lower) == rune) particle.Append(Mark).Append(lower.ToString());
            else particle.Append(Mark).Append(Scalar).Append(rune.Value.ToString("x6"));
        }

        return particle.ToString();
    }
}
