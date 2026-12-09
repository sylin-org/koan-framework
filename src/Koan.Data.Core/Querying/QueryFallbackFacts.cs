using Koan.Core.Diagnostics;
using Koan.Core.Hosting.App;

namespace Koan.Data.Core.Querying;

/// <summary>
/// Says out loud when a read was finished in the framework with every candidate materialized.
///
/// <para>Falling back is not always wrong: a store that cannot express an operator has to be carried, and the
/// JSON floor has no query engine at all. What is wrong is doing it silently. A read that quietly becomes a
/// full read shows the application nothing but a slower response and, eventually, a larger machine.</para>
///
/// <para>A read through the store's query engine records its own decision, the read plan's one fact per read
/// (<c>read-window</c>). This channel is for the two decisions that have no plan: a store with no query engine
/// scanning every candidate (<c>store:{entity}</c>), and an aggregate over a computed selector that Koan
/// evaluates over a full read (<c>query:{entity}</c>). Facts are a snapshot keyed by code and subject, so a hot
/// loop replaces its own entry rather than accumulating.</para>
/// </summary>
internal static class QueryFallbackFacts
{
    /// <summary>An aggregate over a computed selector was evaluated by Koan over a full read of the candidates.</summary>
    public static void RecordComputedAggregate<TEntity>()
        => Write<TEntity>(
            "query",
            $"Reading {typeof(TEntity).Name} was not bounded: the whole candidate set was materialized so " +
            "Koan could finish the aggregate the provider did not.");

    /// <summary>A store with no query engine scanned and materialized every candidate to answer a read.</summary>
    public static void RecordNoQueryEngine<TEntity>()
        => Write<TEntity>(
            "store",
            $"Reading {typeof(TEntity).Name} was not bounded: the provider holds no query engine, so every " +
            "candidate was materialized to answer it.");

    private static void Write<TEntity>(string subject, string summary)
    {
        var services = AppHost.Current;
        if (services?.GetService(typeof(IKoanRuntimeFactRecorder)) is not IKoanRuntimeFactRecorder facts) return;

        var entity = typeof(TEntity).FullName ?? typeof(TEntity).Name;
        facts.Record(new KoanFactDescriptor(
            Infrastructure.Constants.Diagnostics.Codes.QueryFallback,
            KoanFactKind.Capability,
            KoanFactState.Selected,
            $"{subject}:{entity}",
            summary,
            Infrastructure.Constants.Diagnostics.Reasons.QueryFinishedInMemory,
            "Check that the adapter declares the capability it has and that the query uses a shape it can push " +
            "down; where the provider has no query engine, route the Entity to one that does.",
            "Koan.Data.Core",
            entity));
    }
}
