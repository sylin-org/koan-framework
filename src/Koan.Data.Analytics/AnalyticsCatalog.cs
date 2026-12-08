using Koan.Core.Composition;
using Koan.Data.Abstractions.Analytics;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Analytics;

/// <summary>
/// Host-scoped catalog of declared analytics questions, their golden checks, and unknown-question gap telemetry.
/// </summary>
/// <remarks>
/// Questions and golden checks are declared while the host composes and do not change afterwards. The gap log is
/// the one part the running host changes: it is telemetry about asks the catalog could not answer.
/// </remarks>
public sealed class AnalyticsCatalogRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<string, AnalyticsQuestion> _questions = new(StringComparer.Ordinal);
    private readonly List<AnalyticsGoldenQuestion> _golden = [];
    private readonly AnalyticsRecipeGapLog _gapLog = new();

    internal AnalyticsCatalogRegistry() { }

    internal void Register(AnalyticsQuestion question)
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

    internal void RegisterGolden(AnalyticsGoldenQuestion goldenQuestion)
    {
        ArgumentNullException.ThrowIfNull(goldenQuestion);
        lock (_gate) _golden.Add(goldenQuestion);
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

    /// <summary>The golden questions this host declared, in declaration order.</summary>
    public IReadOnlyList<AnalyticsGoldenQuestion> Golden()
    {
        lock (_gate) return _golden.ToArray();
    }

    public void RecordGap(string name) => _gapLog.Record(name);

    public int GapTotalCount => _gapLog.TotalCount;

    public IReadOnlyList<(string Name, DateTimeOffset At)> RecentGaps(int take = 20) => _gapLog.Recent(take);
}

/// <summary>
/// The declared questions, keyed by name — the vocabulary every consumer shares. Declaration is active
/// (a question registers itself when the application's own code constructs it while the host composes), so
/// there is nothing to discover at runtime and nothing for AOT to miss. Reads the calling flow's
/// <see cref="AnalyticsCatalogRegistry"/>: the composing host's, else the bound host's. With no host nothing can
/// have been declared, so reads are empty.
/// </summary>
public static class AnalyticsCatalog
{
    /// <summary>Attaches the host's catalog so constructor-injected readers always resolve one.</summary>
    public static void EnsureAttached(IServiceCollection services)
        => _ = KoanCompositionScope.Attach(services, Create);

    internal static void Declare(AnalyticsQuestion question)
        => Declare($"Analytics.Question(\"{question.Name}\")").Register(question);

    internal static AnalyticsCatalogRegistry Declare(string operation)
        => KoanCompositionScope.Declare(operation, Create);

    internal static AnalyticsCatalogRegistry? Find() => KoanCompositionScope.Find<AnalyticsCatalogRegistry>();

    public static bool TryGet(string name, out AnalyticsQuestion question)
    {
        if (Find() is { } catalog) return catalog.TryGet(name, out question);
        question = null!;
        return false;
    }

    /// <summary>Declared names in catalog order — deterministic, because agents read this.</summary>
    public static IReadOnlyList<string> Names() => Find()?.Names() ?? [];

    public static IReadOnlyList<AnalyticsQuestion> All() => Find()?.All() ?? [];

    public static int Count => Find()?.Count ?? 0;

    private static AnalyticsCatalogRegistry Create() => new();
}
