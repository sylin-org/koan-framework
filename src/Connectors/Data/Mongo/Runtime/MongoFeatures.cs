using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Connector.Mongo.Runtime;

internal static class MongoFeatures
{
    public static readonly FilterSupport Filters = FilterSupport.Of(
        [
            FilterOperator.Eq, FilterOperator.Ne, FilterOperator.Gt, FilterOperator.Gte,
            FilterOperator.Lt, FilterOperator.Lte, FilterOperator.In, FilterOperator.Nin,
            FilterOperator.StartsWith, FilterOperator.EndsWith, FilterOperator.Contains,
            FilterOperator.Exists
        ],
        [
            FilterOperator.Has, FilterOperator.HasAny, FilterOperator.HasAll,
            FilterOperator.HasNone, FilterOperator.Size, FilterOperator.HasContains, FilterOperator.Exists
        ],
        nestedPaths: true,
        ignoreCase: false);

    public static readonly IReadOnlyList<string> All =
    [
        DataCapabilityIds.Persistency,
        DataCapabilityIds.QueryLinq,
        DataCapabilityIds.QueryProviderBoundedPaging,
        DataCapabilityIds.QueryFilter,
        DataCapabilityIds.QueryFilterExecution,
        DataCapabilityIds.QueryLexical,
        DataCapabilityIds.QueryProjection,
        DataCapabilityIds.QueryAggregate,
        DataCapabilityIds.WriteBulkUpsert,
        DataCapabilityIds.WriteBulkDelete,
        DataCapabilityIds.WriteConditionalReplace,
        DataCapabilityIds.WriteConditionalDelete,
        DataCapabilityIds.RetentionTtlIndex,
        DataCapabilityIds.IsolationRowScoped,
        DataCapabilityIds.IsolationContainerScoped,
        DataCapabilityIds.IsolationDatabaseScoped
    ];

    public static void Declare(IDataClaims claims)
    {
        foreach (var capability in All) claims.Capability(capability);
        // Availability is qualified by the selected repository's identity shape.
        claims.Capability(DataCapabilityIds.WriteInsertOnly);
    }
}
