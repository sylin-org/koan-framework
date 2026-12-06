using Koan.Core.Failures;

namespace Koan.Data.Abstractions.Stores;

/// <summary>
/// The data facts a store declares once, as a plain value (data 4). The name grammar is not here: it belongs to the
/// adapter's core profile.
/// </summary>
public sealed record StoreProfile
{
    /// <summary>The smallest <see cref="MaxKeyBytes"/> a store may declare: room for a hashed key.</summary>
    public const int MinimumKeyBytes = 72;

    /// <param name="maxKeyBytes">The largest key text, in UTF-8 bytes, the store accepts; null when it has no limit.</param>
    /// <param name="singleWriterProcess">Only one process writes the store (an in-memory store, a local file).</param>
    /// <param name="memoryResident">The backing records reside in process memory, so predicate filtering runs over an in-memory set.</param>
    /// <param name="failures">Optional native error-code map used by the pipeline to classify store exceptions.</param>
    /// <param name="maxParameters">The largest parameter count a single statement may bind on this store; null when unbounded or not applicable.</param>
    /// <param name="columnsLayout">Whether the store honours <c>StorageLayout.Columns</c> flat-column bindings.</param>
    /// <param name="schemaInvestigation">Whether the store answers <c>DataInstructions.SchemaInvestigate</c>.</param>
    public StoreProfile(
        int? maxKeyBytes = null,
        bool singleWriterProcess = false,
        bool memoryResident = false,
        FailureMap? failures = null,
        int? maxParameters = null,
        bool columnsLayout = false,
        bool schemaInvestigation = false)
    {
        if (maxKeyBytes is < MinimumKeyBytes)
            throw new ArgumentOutOfRangeException(nameof(maxKeyBytes), maxKeyBytes,
                $"A store's largest key must be at least {MinimumKeyBytes} bytes, so a longer identity's hashed key fits.");
        if (maxParameters is <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxParameters), maxParameters,
                "A store's maximum statement parameter count must be positive when declared.");
        MaxKeyBytes = maxKeyBytes;
        SingleWriterProcess = singleWriterProcess;
        MemoryResident = memoryResident;
        Failures = failures;
        MaxParameters = maxParameters;
        ColumnsLayout = columnsLayout;
        SchemaInvestigation = schemaInvestigation;
    }

    /// <summary>
    /// The largest key text, in UTF-8 bytes, the store accepts; null when it has no limit. The framework issues a longer
    /// identity's key as a stable hashed form within it.
    /// </summary>
    public int? MaxKeyBytes { get; }

    /// <summary>Only one process writes the store, so the framework's in-process gate is a real guard for its writes.</summary>
    public bool SingleWriterProcess { get; }

    /// <summary>Whether the backing records are resident in process memory, not merely materialized while scanning.</summary>
    public bool MemoryResident { get; }

    /// <summary>The native error-code map declared by the store, or null when unmapped.</summary>
    public FailureMap? Failures { get; }

    /// <summary>The largest parameter count a single statement may bind on this store, or null when unbounded.</summary>
    public int? MaxParameters { get; }

    /// <summary>Whether the store binds <c>StorageLayout.Columns</c> flat-column tables (data §5 layout fact).</summary>
    public bool ColumnsLayout { get; }

    /// <summary>Whether the store answers <c>DataInstructions.SchemaInvestigate</c> (data §5 store fact).</summary>
    public bool SchemaInvestigation { get; }
}
