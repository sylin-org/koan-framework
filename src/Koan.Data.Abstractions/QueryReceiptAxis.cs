namespace Koan.Data.Abstractions;

/// <summary>The query execution axis whose provider receipt is inconsistent with the request.</summary>
public enum QueryReceiptAxis
{
    Filter,
    /// <summary>The window: the order, the seek and the take, applied whole or not at all.</summary>
    Window,
    Count,
    Bound,
    Projection
}
