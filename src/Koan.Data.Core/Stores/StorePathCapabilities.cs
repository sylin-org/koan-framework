using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Analytics;

namespace Koan.Data.Core.Stores;

/// <summary>Capabilities bound once when a path is built. The token projection remains until D6.</summary>
internal sealed record StorePathCapabilities<TEntity>(
    string Name,
    CapabilitySet Tokens,
    bool Primitive = false,
    bool Query = false,
    bool BoundedCandidates = false,
    bool Aggregate = false,
    bool RawQuery = false,
    bool Lexical = false,
    bool Instructions = false,
    bool ConditionalReplace = false,
    bool ConditionalDelete = false,
    bool Insert = false,
    bool MutationOutcome = false,
    IStoreGeneratedIdentity? Identity = null,
    ICounterpartQueryRepository? Counterpart = null,
    IAnalyticsQueryComposer<TEntity>? Analytics = null)
    where TEntity : class;
