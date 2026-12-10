using Koan.Data.Abstractions;

namespace Koan.Mcp.Execution;

/// <summary>
/// What a remote caller is told of a failure nobody declared. A provider or driver exception names hosts, statements, tables and paths,
/// so the caller gets a reference and the log keeps the exception under it; the route tools answer the same way. The one exception is
/// a failure whose message Koan writes for the caller to read, which is the text of <see cref="StoredValueException"/>.
/// </summary>
internal static class McpFailure
{
    /// <summary>A reference a caller can quote and the log carries beside the exception.</summary>
    public static string Reference() => Koan.Core.StringId.New();

    /// <summary>The words of <paramref name="failure"/> for the caller, under <paramref name="reference"/>.</summary>
    public static string Say(Exception failure, string reference)
        => Declared(failure) ? failure.Message : $"It failed. Reference {reference}.";

    /// <summary>
    /// A refusal the framework raises on purpose carries a message written for the caller: field access refusals, an
    /// unauthorized or unsupported request, an argument or validation refusal, an invalid filter, a stored value's correction.
    /// Only an unexpected exception is told by reference.
    /// </summary>
    private static bool Declared(Exception failure)
        => failure is StoredValueException
            or UnauthorizedAccessException
            or NotSupportedException
            or ArgumentException
            or Koan.Data.Abstractions.Filtering.FilterParseException;
}
