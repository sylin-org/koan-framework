namespace Koan.Benchmarks.Harness;

/// <summary>Turns an exception into the one-line reason a failed case reports.</summary>
internal static class Failures
{
    private const int MaxReasonLength = 600;

    public static string Describe(Exception exception)
    {
        var root = exception;
        while (root is AggregateException { InnerExceptions.Count: 1 } aggregate) root = aggregate.InnerExceptions[0];

        var text = $"{root.GetType().Name}: {FirstLine(root.Message)}";
        if (root.InnerException is { } inner)
            text += $" (inner {inner.GetType().Name}: {FirstLine(inner.Message)})";
        return Truncate(text);
    }

    public static string Truncate(string text)
        => text.Length <= MaxReasonLength ? text : string.Concat(text.AsSpan(0, MaxReasonLength), "...");

    private static string FirstLine(string message)
    {
        var end = message.IndexOfAny(['\r', '\n']);
        return end < 0 ? message : message[..end];
    }
}
