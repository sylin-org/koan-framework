namespace Koan.Data.Relational;

/// <summary>
/// Relational options shared by every relational adapter, bound from <c>Koan:Data:Relational</c>.
/// </summary>
public sealed class RelationalOptions
{
    /// <summary>
    /// Lowers the most parameters one statement may bind below what the adapter's dialect declares
    /// (<c>StoreProfile.MaxParameters</c>); it never raises it. Reads, removes, writes and filters chunk or lower
    /// their sets to fit. Null keeps the declared limit. A small value is how a deployment stays under a proxy's
    /// or a managed service's tighter cap, and how a spec proves the boundary without volume.
    /// </summary>
    [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue)]
    public int? MaxParameters { get; set; }

    /// <summary>The limit in force: the smaller of what the dialect declares and what is configured; null when neither bounds.</summary>
    internal static int? Effective(int? declared, int? configured) => (declared, configured) switch
    {
        (null, var c) => c,
        (var d, null) => d,
        (var d, var c) => Math.Min(d.Value, c.Value),
    };
}
