namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>
/// The bounds a Contract spec declares small (TEST-0004): a boundary is proven at the boundary, so a statement's parameter
/// limit is lowered through <c>Koan:Data:Relational:MaxParameters</c> and a few rows sit past it, where the Saturation tier
/// needs tens of thousands. A store with no such limit ignores the setting and answers the same questions.
/// </summary>
public static class DeclaredBounds
{
    /// <summary>The statement parameter limit a boundary spec declares.</summary>
    public const int ParameterLimit = 10;

    /// <summary>A count of ids that crosses <see cref="ParameterLimit"/> several times.</summary>
    public const int PastTheParameterLimit = 35;

    /// <summary>A set just past <see cref="ParameterLimit"/>.</summary>
    public const int JustPastTheParameterLimit = ParameterLimit + 2;

    /// <summary>Two sets that together pass <see cref="ParameterLimit"/>, each under it.</summary>
    public const int PairPastTheParameterLimit = ParameterLimit / 2 + 2;

    /// <summary>The setting that declares <see cref="ParameterLimit"/>.</summary>
    public static readonly KeyValuePair<string, string?>[] SmallLimit =
        [new("Koan:Data:Relational:MaxParameters", ParameterLimit.ToString(System.Globalization.CultureInfo.InvariantCulture))];
}
