namespace Koan.Testing;

/// <summary>
/// The one hostile-input corpus every store-facing conformance spec runs: entity specs
/// (<see cref="EntityConformanceSpecs{TEntity, TKey}"/>) and the data adapter kit share it, so a value an adapter must
/// preserve is declared once.
/// </summary>
public static class HostileInputs
{
    /// <summary>String values an application can store. Every value is distinct, so a query for one finds exactly its holder.</summary>
    public static IReadOnlyList<string> Values { get; } =
    [
        "'",
        "\"",
        "\\",
        "'; DROP TABLE x;--",
        "%",
        "_",
        "$where",
        "{\"$ne\":null}",
        "\u0001",
        new string('x', 300),
        "\U0001F600",
        "  spaced  ",
        "spaced",
        ".",
        "..",
    ];

    /// <summary>Ids an application could plausibly use. An adapter may refuse one with an <see cref="ArgumentException"/>.</summary>
    public static IReadOnlyList<string> Ids { get; } = ["o'brien", "has space", "100%", "a/b"];

    /// <summary>A value rendered for a failure message: control characters escaped, long values summarized.</summary>
    public static string Show(string value)
        => value.Length > 40 ? $"<{value.Length} chars>" : "\"" + string.Concat(value.Select(c => char.IsControl(c) ? $"\\u{(int)c:x4}" : c.ToString())) + "\"";
}
