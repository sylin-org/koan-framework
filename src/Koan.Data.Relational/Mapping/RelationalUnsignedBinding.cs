namespace Koan.Data.Relational.Mapping;

/// <summary>
/// The signed value a driver binds for an unsigned CLR integer. Npgsql and SqlClient have no parameter type for
/// <see cref="ushort"/>, <see cref="uint"/> or <see cref="ulong"/>, yet the stores hold them as <c>integer</c>/<c>bigint</c>
/// (or <c>numeric</c> past <see cref="long.MaxValue"/>); a filter, a window seek and a write bind the same widened value.
/// A dialect whose driver cannot bind unsigned parameters calls this from its <c>Bind</c>.
/// </summary>
public static class RelationalUnsignedBinding
{
    public static object? Widen(object? value) => value switch
    {
        ushort v => (int)v,
        uint v => (long)v,
        ulong v => v <= long.MaxValue ? (object)(long)v : (decimal)v,
        _ => value
    };
}
