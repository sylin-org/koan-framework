using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.Firebird.Runtime;

/// <summary>What Firebird can hold, so the schema owner knows what to ask of it.</summary>
internal sealed class FirebirdStoreFeatures : IRelationalStoreFeatures
{
    internal static readonly FirebirdStoreFeatures Instance = new();

    private FirebirdStoreFeatures() { }

    public string ProviderName => Infrastructure.Constants.Provider;

    /// <summary>Firebird 5 ships no JSON functions; structured values are opaque text to its planner.</summary>
    public bool SupportsJsonFunctions => false;

    public bool SupportsPersistedComputedColumns => false;

    /// <summary>Flat physical columns and 1-segment shadow columns index directly.</summary>
    public bool SupportsMappedIndexes => true;

    /// <summary>Top-level scalars and managed fields mirror into shadow columns read by the planner.</summary>
    public bool SupportsRewriteFreeExpressionIndexes => true;

    public bool SupportsManagedFieldIndexParts => true;

    public bool SupportsNativeTtl => false;
}
