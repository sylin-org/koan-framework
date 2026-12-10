using Koan.AI.Contracts;

namespace Koan.AI.Routing;

/// <summary>
/// The answer to "which source serves <paramref name="Verb"/>". A null <paramref name="Source"/> is the verb's own
/// verdict: no source serves it, <paramref name="Reason"/> says why in a word (<c>refused</c>, <c>none</c>) and
/// <paramref name="Why"/> and <paramref name="Correction"/> say what to change.
/// </summary>
/// <param name="Verb">The verb.</param>
/// <param name="Source">The source that serves it, by provider id; null when none does.</param>
/// <param name="Reason">How the source was chosen (<c>configured</c>, <c>signed-in-cli</c>, <c>priority</c>,
/// <c>selected</c>), or why none was (<c>refused</c>, <c>none</c>).</param>
/// <param name="Why">The reason in a sentence.</param>
/// <param name="Correction">What to change; null when nothing needs changing.</param>
public sealed record AiElected(AiVerb Verb, string? Source, string Reason, string Why, string? Correction);

/// <summary>
/// The one election record of a host (Ai§7): one <see cref="AiElected"/> per verb. Compose writes it once; a runtime
/// selection replaces one verb's record; reset returns to compose's. Readers see one immutable map, swapped whole.
/// </summary>
public sealed class AiElection
{
    private static readonly IReadOnlyDictionary<AiVerb, AiElected> Empty = new Dictionary<AiVerb, AiElected>();

    private IReadOnlyDictionary<AiVerb, AiElected> _current = Empty;
    private IReadOnlyDictionary<AiVerb, AiElected> _composed = Empty;
    private IReadOnlyDictionary<AiVerb, AiElected> _callers = Empty;

    /// <summary>The record of every verb compose decided, as it stands now.</summary>
    public IReadOnlyDictionary<AiVerb, AiElected> Current => Volatile.Read(ref _current);

    /// <summary>
    /// AI-0050: the record of <paramref name="verb"/> for a prompt a remote caller wrote, read when <see cref="For"/>
    /// names a source that does not take one: compose's choice among the sources that do, by the same rules. A runtime
    /// selection does not change it.
    /// </summary>
    internal AiElected ForCaller(AiVerb verb)
        => Volatile.Read(ref _callers).TryGetValue(verb, out var elected)
            ? elected
            : new AiElected(verb, null, "none", $"no source that takes a caller's prompt serves {verb} in this host",
                null);

    /// <summary>The record of <paramref name="verb"/>; a <c>none</c> record when nothing was decided for it.</summary>
    public AiElected For(AiVerb verb)
        => Current.TryGetValue(verb, out var elected)
            ? elected
            : new AiElected(verb, null, "none", $"No AI source serves {verb} in this host.",
                "Reference a Koan AI connector that offers it, or configure one.");

    /// <summary>The verbs whose record names <paramref name="source"/>.</summary>
    public IReadOnlySet<AiVerb> VerbsOf(string source)
        => Current.Values
            .Where(elected => string.Equals(elected.Source, source, StringComparison.OrdinalIgnoreCase))
            .Select(static elected => elected.Verb)
            .ToHashSet();

    internal void Compose(IEnumerable<AiElected> records, IEnumerable<AiElected>? callers = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        var composed = records.ToDictionary(static elected => elected.Verb);
        Volatile.Write(ref _callers, callers?.ToDictionary(static elected => elected.Verb) ?? Empty);
        Volatile.Write(ref _composed, composed);
        Volatile.Write(ref _current, composed);
    }

    internal void Replace(AiElected elected)
    {
        ArgumentNullException.ThrowIfNull(elected);
        while (true)
        {
            var current = Current;
            var next = new Dictionary<AiVerb, AiElected>(current) { [elected.Verb] = elected };
            if (ReferenceEquals(Interlocked.CompareExchange(ref _current, next, current), current)) return;
        }
    }

    internal void Reset() => Volatile.Write(ref _current, Volatile.Read(ref _composed));
}
