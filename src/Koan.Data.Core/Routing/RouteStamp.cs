using Koan.Core.Providers;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;

namespace Koan.Data.Core.Routing;

/// <summary>
/// One route decision before anything is allocated for it: the elected factory, the source plan and the authority's
/// revision and content generation when it was read. A <see cref="SourceBinding"/> is keyed by it, so a lookup that
/// finds its binding allocates no <see cref="DataRouteBinding"/>; <see cref="Decide"/> makes the decision for a caller
/// that holds one.
/// </summary>
internal readonly record struct RouteStamp(
    IDataAdapterFactory Factory,
    string Source,
    ProviderSelectionReceipt Receipt,
    DataSourcePlan Plan,
    DataRouteOrigin Origin,
    long AuthorityRevision,
    long ContentGeneration)
{
    public bool IsDefaultDerived => Origin == DataRouteOrigin.Default;

    public DataRouteBinding Bind() => new(Plan, Origin, AuthorityRevision, ContentGeneration);

    public AdapterResolutionDecision Decide() => new(Factory, Source, Receipt, Bind());
}
