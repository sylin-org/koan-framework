using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Stores;

namespace Koan.Data.Core.Stores;

/// <summary>Capabilities bound once when a path is built.</summary>
internal sealed record StorePathCapabilities<TEntity>(
    string Name,
    DataCapabilities Bound,
    IStoreGeneratedIdentity? Identity = null,
    ICounterpartQueryRepository? Counterpart = null,
    IAnalyticsQueryComposer<TEntity>? Analytics = null,
    IIndexStore? IndexStore = null)
    where TEntity : class
{
    public bool Primitive => Bound.Primitive;
    public bool Query => Bound.Query;
    public bool BoundedCandidates => Bound.BoundedCandidates;
    public bool Aggregate => Bound.Aggregate;
    public bool RawQuery => Bound.RawQuery;
    public bool Lexical => Bound.Lexical;
    public bool Instructions => Bound.Instructions;
    public bool ConditionalReplace => Bound.ConditionalReplace;
    public bool ConditionalDelete => Bound.ConditionalDelete;
    public bool Insert => Bound.InsertOnly;
    public bool MutationOutcome => Bound.MutationOutcomes;
}
