using System.Diagnostics.CodeAnalysis;
using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Analytics;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Analytics;

/// <summary>
/// Host-scoped catalog of declared analytics questions and unknown-question gap telemetry.
/// </summary>
public sealed class AnalyticsCatalogRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, AnalyticsQuestion> _questions = new(StringComparer.Ordinal);
    private readonly AnalyticsRecipeGapLog _gapLog = new();

    internal AnalyticsCatalogRegistry() { }

    public void Register(AnalyticsQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        lock (_gate)
        {
            if (_questions.ContainsKey(question.Name))
                throw new InvalidOperationException(
                    $"An analytics question named '{question.Name}' is already declared. " +
                    "Question names are the shared contract between code, endpoints, and agents — " +
                    "rename one of the declarations instead of overloading it.");
            _questions.Add(question.Name, question);
        }
    }

    public bool TryGet(string name, out AnalyticsQuestion question)
    {
        lock (_gate) return _questions.TryGetValue(name, out question!);
    }

    /// <summary>Declared names in catalog order — deterministic, because agents read this.</summary>
    public IReadOnlyList<string> Names()
    {
        lock (_gate) return _questions.Keys.OrderBy(static name => name, StringComparer.Ordinal).ToArray();
    }

    public IReadOnlyList<AnalyticsQuestion> All()
    {
        lock (_gate) return _questions.Values.OrderBy(static question => question.Name, StringComparer.Ordinal).ToArray();
    }

    public int Count { get { lock (_gate) return _questions.Count; } }

    public void RecordGap(string name) => _gapLog.Record(name);

    public int GapTotalCount => _gapLog.TotalCount;

    public IReadOnlyList<(string Name, DateTimeOffset At)> RecentGaps(int take = 20) => _gapLog.Recent(take);

    internal static AnalyticsCatalogRegistry CreateSeededFrom(AnalyticsCatalogRegistry source)
    {
        var registry = new AnalyticsCatalogRegistry();
        lock (source._gate)
        {
            foreach (var entry in source._questions)
            {
                registry._questions.Add(entry.Key, entry.Value);
            }
        }
        return registry;
    }
}

/// <summary>
/// The declared questions, keyed by name — the vocabulary every consumer shares. Declaration is active
/// (a question registers itself when the application's own code constructs it), so there is nothing to
/// discover at runtime and nothing for AOT to miss. Backed by the active host's <see cref="AnalyticsCatalogRegistry"/>
/// (<c>KoanCompositionScope</c> -> <c>AppHost.Current</c> -> hostless fallback).
/// </summary>
public static class AnalyticsCatalog
{
    private static readonly AnalyticsCatalogRegistry FallbackCatalog = new();

    internal static AnalyticsCatalogRegistry CurrentRegistry => Current();

    internal static int FallbackCount => FallbackCatalog.Count;

    public static void EnsureAttached(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = Attach(services);
    }

    public static void Register(AnalyticsQuestion question) => Current().Register(question);

    public static bool TryGet(string name, out AnalyticsQuestion question) => Current().TryGet(name, out question);

    /// <summary>Declared names in catalog order — deterministic, because agents read this.</summary>
    public static IReadOnlyList<string> Names() => Current().Names();

    public static IReadOnlyList<AnalyticsQuestion> All() => Current().All();

    public static int Count => Current().Count;

    private static AnalyticsCatalogRegistry Current()
    {
        if (KoanCompositionScope.TryGetServices(out var services))
            return Attach(services);
        if (TryGetService(AppHost.Current, out var hostCatalog))
            return hostCatalog;
        return FallbackCatalog;
    }

    private static AnalyticsCatalogRegistry Attach(IServiceCollection services)
    {
        var catalog = FindAttached(services);
        if (catalog is not null) return catalog;
        catalog = AnalyticsCatalogRegistry.CreateSeededFrom(FallbackCatalog);
        services.AddSingleton(catalog);
        return catalog;
    }

    private static AnalyticsCatalogRegistry? FindAttached(IServiceCollection services)
        => services.Where(static descriptor => descriptor.ServiceType == typeof(AnalyticsCatalogRegistry))
            .Select(static descriptor => descriptor.ImplementationInstance)
            .OfType<AnalyticsCatalogRegistry>()
            .LastOrDefault();

    private static bool TryGetService(IServiceProvider? services, [NotNullWhen(true)] out AnalyticsCatalogRegistry? catalog)
    {
        catalog = null;
        if (services is null) return false;
        try
        {
            catalog = services.GetService(typeof(AnalyticsCatalogRegistry)) as AnalyticsCatalogRegistry;
            return catalog is not null;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }
}
