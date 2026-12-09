using AwesomeAssertions;
using Koan.Core.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>
/// Fails a spec when the framework finished part of a query in memory that the store was asked to do.
///
/// <para>Comparing answers cannot see this. A filter evaluated in memory, a sort finished by the framework, a
/// page taken after materializing — all of them return exactly the right rows, so an oracle that checks rows
/// stays green while the query quietly reads the whole table. Every pushdown gap found in this repository was
/// found by reading adapter source, never by a passing suite noticing.</para>
///
/// <para>Koan records the fallback where it decides it, so the runtime explanation doubles as the assertion:
/// this reads the same facts an operator would read at <c>/.well-known/Koan/facts</c>. Two channels say it. The read
/// plan's one fact per read shape (<c>read:{entity}:{verb}[:{order}]</c>, READ-WINDOW §3) says Koan judged the
/// comparison or the take (<c>koan-judged</c>) or applied a filter the store could not; the query-fallback channel says a
/// store with no query engine scanned every candidate (<c>store:{entity}</c>) or Koan finished a computed aggregate
/// (<c>query:{entity}</c>).</para>
/// </summary>
public static class PushdownGuard
{
    private const string FallbackCode = "koan.data.query.fallback";
    private const string ReadPlanCode = "koan.data.read.plan";
    private const string KoanJudged = "koan-judged";
    // The read plan's own wording when Koan applies a filter the store cannot (ReadPlan.Describe).
    private const string KoanFiltered = "Koan applies the filter the store cannot";

    /// <summary>Runs <paramref name="work"/> and fails if it left a new in-memory-fallback fact behind.</summary>
    public static Task NothingFallsBack(IServiceProvider services, string what, Func<Task> work)
        => NothingFallsBackCore(services, what, work, entity: null);

    /// <summary>
    /// Runs <paramref name="work"/> and fails if queries for <typeparamref name="TEntity"/> left a new
    /// in-memory-fallback fact behind (ignoring unrelated background housekeeping queries).
    /// </summary>
    public static Task NothingFallsBack<TEntity>(IServiceProvider services, string what, Func<Task> work)
        => NothingFallsBackCore(services, what, work, typeof(TEntity).FullName ?? typeof(TEntity).Name);

    private static async Task NothingFallsBackCore(
        IServiceProvider services,
        string what,
        Func<Task> work,
        string? entity)
    {
        var before = FallbacksCore(services, entity);
        await work();
        var after = FallbacksCore(services, entity);

        after.Where(fact => !before.Contains(fact)).Should().BeEmpty(
            $"{what} must be executed by the store, not finished in memory");
    }

    /// <summary>The fallback facts the host currently holds, as "subject: summary" for a legible failure.</summary>
    public static IReadOnlyCollection<string> Fallbacks(IServiceProvider services)
        => FallbacksCore(services, entity: null);

    /// <summary>The fallback facts recorded for reads of <typeparamref name="TEntity"/>: the read plan's facts where Koan
    /// did the work, and a computed aggregate Koan finished. A store's lack of a query engine is a fact about the store
    /// (<c>store:{entity}</c>), read by <see cref="Fallbacks(IServiceProvider)"/>.</summary>
    public static IReadOnlyCollection<string> Fallbacks<TEntity>(IServiceProvider services)
        => FallbacksCore(services, typeof(TEntity).FullName ?? typeof(TEntity).Name);

    private static IReadOnlyCollection<string> FallbacksCore(IServiceProvider services, string? entity)
    {
        var facts = services.GetService<IKoanRuntimeFacts>();
        if (facts is null) return [];
        return facts.Current.Facts
            .Where(fact => IsFallback(fact) && (entity is null || OfEntity(fact.Subject, entity)))
            .Select(fact => $"{fact.Subject}: {fact.Summary}")
            .ToArray();
    }

    private static bool IsFallback(KoanFact fact)
        => string.Equals(fact.Code, FallbackCode, StringComparison.Ordinal) ||
           string.Equals(fact.Code, ReadPlanCode, StringComparison.Ordinal) && fact.State == KoanFactState.Selected &&
           (string.Equals(fact.ReasonCode, KoanJudged, StringComparison.Ordinal) ||
            fact.Summary.Contains(KoanFiltered, StringComparison.Ordinal));

    private static bool OfEntity(string subject, string entity)
        => string.Equals(subject, $"query:{entity}", StringComparison.Ordinal) ||
           string.Equals(subject, $"read:{entity}", StringComparison.Ordinal) ||
           subject.StartsWith($"read:{entity}:", StringComparison.Ordinal);
}
