namespace Koan.Core.Naming;

/// <summary>
/// The grammar an adapter's names follow (core layer 5.7): the longest name in UTF-8 bytes and the case rule. A family
/// issues its names under it through <see cref="IdentifierComposer"/>; a name past the limit is issued in its hashed form.
/// Allowed characters join the grammar with the first family that needs them.
/// </summary>
public sealed record NameGrammar
{
    /// <summary>The longest name in UTF-8 bytes, or null when the store sets no limit. Positive when declared.</summary>
    public int? MaxBytes { get; init; }

    /// <summary>The case rule for a name's readable part.</summary>
    public NameCasing Casing { get; init; } = NameCasing.AsIs;

    /// <summary>The ASCII/UTF characters permitted verbatim in issued names, or null when unrestricted (R58).</summary>
    public string? AllowedCharacters { get; init; }

    /// <summary>No limit, cased as given.</summary>
    public static NameGrammar Unbounded { get; } = new();
}
