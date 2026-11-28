using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Relational.Linq;

namespace Koan.Data.Relational.Execution;

/// <summary>
/// Shared capability tokens common to relational repositories built on
/// <see cref="RelationalRepositoryBase{TEntity, TKey}"/>.
/// </summary>
public static class RelationalFeatures
{
    public static readonly IReadOnlyList<Capability> SharedQuery =
    [
        DataCaps.Query.Linq,
        DataCaps.Query.String,
        DataCaps.Query.ProviderBoundedPaging,
        DataCaps.Query.Filter,
        DataCaps.Query.FilterExecution,
        DataCaps.Query.Projection,
        DataCaps.Query.Aggregate
    ];

    public static void Describe(ICapabilities capabilities, FilterSupport? filterSupport = null)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        foreach (var capability in SharedQuery)
            capabilities.Add(capability);
        capabilities
            .Add(DataCaps.Query.Filter, filterSupport ?? RelationalFilterSupport.Default)
            .Add(DataCaps.Query.FilterExecution, new FilterExecutionProfile(FilterExecutionKind.Native));
    }
}
