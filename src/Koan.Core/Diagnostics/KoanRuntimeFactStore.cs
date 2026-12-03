using System.Collections.Concurrent;
using Koan.Core.Infrastructure;

namespace Koan.Core.Diagnostics;

/// <summary>
/// The host's runtime facts: those recorded here, and those its sources (<see cref="IKoanFactSource"/>) state when
/// asked. A hot path records the same decision over and over (every fallback query, every stream), so recording a fact
/// that is already held unchanged takes no lock and writes nothing; a changed fact is written and marks the envelope
/// stale, as does a source's new version. The ordered envelope is built once per change, when it is next read.
/// </summary>
/// <param name="sources">The fact sources, resolved on first read (a source may itself depend on the recorder).</param>
internal sealed class KoanRuntimeFactStore(Func<IEnumerable<IKoanFactSource>>? sources = null)
    : IKoanRuntimeFacts, IKoanRuntimeFactRecorder
{
    private IKoanFactSource[]? _sources;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, KoanFact> _facts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _collectedFactIds = new(StringComparer.Ordinal);
    private readonly string _sessionId = Guid.CreateVersion7().ToString("n");
    // Bumped by every write here. The envelope's sequence is this plus every source's version: it counts changes, and an
    // envelope is current while its own Sequence equals that sum. The envelope carries the sequence it was built at, so
    // the check cannot pair one envelope with another build's sequence.
    private long _version;
    private bool _complete;
    private KoanFactEnvelope? _current;

    public KoanFactEnvelope Current
    {
        get
        {
            var current = Volatile.Read(ref _current);
            if (current is not null && current.Sequence == Sequence()) return current;
            lock (_gate)
            {
                var sequence = Sequence();
                return _current is not null && _current.Sequence == sequence ? _current : Build(sequence);
            }
        }
    }

    internal KoanFactEnvelope Replace(IEnumerable<KoanFact> facts, bool complete)
    {
        ArgumentNullException.ThrowIfNull(facts);

        lock (_gate)
        {
            foreach (var id in _collectedFactIds) _facts.TryRemove(id, out _);
            _collectedFactIds.Clear();
            foreach (var fact in facts)
            {
                _facts[fact.Id] = fact;
                _collectedFactIds.Add(fact.Id);
            }
            _complete = complete;
            Interlocked.Increment(ref _version);
            return Build(Sequence());
        }
    }

    public void Record(KoanFactDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var fact = KoanFact.Create(
            descriptor.Code,
            descriptor.Kind,
            descriptor.State,
            descriptor.Subject,
            descriptor.Summary,
            descriptor.ReasonCode,
            descriptor.Correction,
            descriptor.Source,
            descriptor.CorrelationId,
            descriptor.ObservedAtUtc);

        // The decision is already held as it stands: nothing to write, no lock taken.
        if (_facts.TryGetValue(fact.Id, out var held) && SameDecision(held, fact)) return;

        lock (_gate)
        {
            _facts[fact.Id] = fact;
            Interlocked.Increment(ref _version);
        }
    }

    /// <summary>Whether two facts with one id say the same thing; when it was observed is not part of the decision.</summary>
    private static bool SameDecision(KoanFact held, KoanFact fact) =>
        held.Kind == fact.Kind &&
        held.State == fact.State &&
        string.Equals(held.Summary, fact.Summary, StringComparison.Ordinal) &&
        string.Equals(held.ReasonCode, fact.ReasonCode, StringComparison.Ordinal) &&
        string.Equals(held.Correction, fact.Correction, StringComparison.Ordinal) &&
        string.Equals(held.Source, fact.Source, StringComparison.Ordinal) &&
        string.Equals(held.CorrelationId, fact.CorrelationId, StringComparison.Ordinal);

    // Read before the facts it labels: a source moves its version after its change, so facts read after this are never
    // older than it.
    private long Sequence()
    {
        var sequence = Volatile.Read(ref _version);
        foreach (var source in Sources()) sequence += source.Version;
        return sequence;
    }

    private IKoanFactSource[] Sources()
    {
        if (Volatile.Read(ref _sources) is { } resolved) return resolved;
        Interlocked.CompareExchange(ref _sources, [.. sources?.Invoke() ?? []], null);
        return _sources!;
    }

    /// <summary>Builds the ordered envelope for the facts held now and those the sources state. Runs under the gate.</summary>
    private KoanFactEnvelope Build(long version)
    {
        var stated = Sources().SelectMany(static source => source.Facts()).Select(static descriptor => KoanFact.Create(
            descriptor.Code,
            descriptor.Kind,
            descriptor.State,
            descriptor.Subject,
            descriptor.Summary,
            descriptor.ReasonCode,
            descriptor.Correction,
            descriptor.Source,
            descriptor.CorrelationId,
            descriptor.ObservedAtUtc));
        var ordered = _facts.Values
            .Concat(stated)
            .OrderBy(fact => fact.Kind)
            .ThenBy(fact => fact.Code, StringComparer.Ordinal)
            .ThenBy(fact => fact.Subject, StringComparer.Ordinal)
            .ThenBy(fact => fact.CorrelationId, StringComparer.Ordinal)
            .ToArray();

        var built = new KoanFactEnvelope(
            Constants.Diagnostics.FactSchemaVersion,
            version,
            _sessionId,
            DateTimeOffset.UtcNow,
            _complete,
            ordered);
        Volatile.Write(ref _current, built);
        return built;
    }
}
