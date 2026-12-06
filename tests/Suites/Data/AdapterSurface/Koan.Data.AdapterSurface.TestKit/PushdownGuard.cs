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
/// this reads the same fact an operator would read at <c>/.well-known/Koan/facts</c>.</para>
/// </summary>
public static class PushdownGuard
{
    private const string FallbackCode = "koan.data.query.fallback";

    /// <summary>Runs <paramref name="work"/> and fails if it left a new in-memory-fallback fact behind.</summary>
    public static Task NothingFallsBack(IServiceProvider services, string what, Func<Task> work)
        => NothingFallsBackCore(services, what, work, subjectPrefix: null);

    /// <summary>
    /// Runs <paramref name="work"/> and fails if queries for <typeparamref name="TEntity"/> left a new
    /// in-memory-fallback fact behind (ignoring unrelated background housekeeping queries).
    /// </summary>
    public static Task NothingFallsBack<TEntity>(IServiceProvider services, string what, Func<Task> work)
        => NothingFallsBackCore(services, what, work, SubjectOf<TEntity>());

    private static async Task NothingFallsBackCore(
        IServiceProvider services,
        string what,
        Func<Task> work,
        string? subjectPrefix)
    {
        var before = FallbacksCore(services, subjectPrefix);
        await work();
        var after = FallbacksCore(services, subjectPrefix);

        after.Where(fact => !before.Contains(fact)).Should().BeEmpty(
            $"{what} must be executed by the store, not finished in memory");
    }

    /// <summary>The fallback facts the host currently holds, as "subject: summary" for a legible failure.</summary>
    public static IReadOnlyCollection<string> Fallbacks(IServiceProvider services)
        => FallbacksCore(services, subjectPrefix: null);

    /// <summary>The fallback facts recorded for queries targeting <typeparamref name="TEntity"/>.</summary>
    public static IReadOnlyCollection<string> Fallbacks<TEntity>(IServiceProvider services)
        => FallbacksCore(services, SubjectOf<TEntity>());

    private static IReadOnlyCollection<string> FallbacksCore(IServiceProvider services, string? subjectPrefix)
    {
        var facts = services.GetService<IKoanRuntimeFacts>();
        if (facts is null) return [];
        return facts.Current.Facts
            .Where(fact => string.Equals(fact.Code, FallbackCode, StringComparison.Ordinal)
                && (subjectPrefix is null || string.Equals(fact.Subject, subjectPrefix, StringComparison.Ordinal)))
            .Select(fact => $"{fact.Subject}: {fact.Summary}")
            .ToArray();
    }

    private static string SubjectOf<TEntity>()
        => $"query:{typeof(TEntity).FullName ?? typeof(TEntity).Name}";
}
