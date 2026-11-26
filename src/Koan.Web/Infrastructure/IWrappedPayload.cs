namespace Koan.Web.Infrastructure;

/// <summary>
/// Inspectable payload wrapper contract allowing output transformers and summary projections
/// to transform the inner item or collection without discarding envelope metadata (e.g., cursor or access manifest).
/// </summary>
internal interface IWrappedPayload
{
    object? Inner { get; }

    object Rewrap(object? transformed);
}

internal static class WrappedPayload
{
    public static object? Unwrap(object? value)
    {
        while (value is IWrappedPayload wrapper)
        {
            value = wrapper.Inner;
        }

        return value;
    }

    public static object? Transform(object? value, Func<object, object?> transform)
    {
        if (value is IWrappedPayload wrapper)
        {
            var innerTransformed = Transform(wrapper.Inner, transform);
            return ReferenceEquals(innerTransformed, wrapper.Inner)
                ? value
                : wrapper.Rewrap(innerTransformed);
        }

        return value is null ? null : transform(value);
    }
}
