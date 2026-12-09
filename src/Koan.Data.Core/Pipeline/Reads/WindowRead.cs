using Koan.Data.Abstractions;

namespace Koan.Data.Core.Pipeline.Reads;

/// <summary>
/// One Entity read the executor answers (READ-WINDOW §3): its verb and its definition, whose order, seek and take are the
/// read's window. A keyset page carries its order, its seek and a take of N+1 in <see cref="Query"/>; a numbered page its
/// page and size.
/// </summary>
internal sealed record WindowRequest(ReadVerb Verb, QueryDefinition Query)
{
    /// <summary>The most candidates an unpaged read examines before it reports the safety limit exceeded.</summary>
    public int? ExaminationCap { get; init; }

    /// <summary>Whether the executor runs the load lifecycle on the rows it returns. A caller that takes fewer rows than it
    /// reads (a keyset page reads one past its size) loads only the rows it hands out, itself.</summary>
    public bool Load { get; init; } = true;

    /// <summary>The caller marked bounded paging <c>Required</c>: a read the store does not judge in bounded calls is
    /// refused rather than taken by Koan over its candidates read whole.</summary>
    public bool BoundedRequired { get; init; }
}

/// <summary>What one read returns: its rows, the total when one was asked and could be known in the read, and its evidence.</summary>
internal sealed record WindowRead<TEntity>(IReadOnlyList<TEntity> Items)
{
    /// <summary>The total matching rows, or null when none was asked or the read could not know it (the caller counts).</summary>
    public long? Total { get; init; }
    public bool IsEstimate { get; init; }
    public CountExecutionKind CountExecution { get; init; }
    public IQueryReadEvidence? Evidence { get; init; }
    /// <summary>The unpaged read crossed its examination cap; <see cref="Total"/> holds what was seen.</summary>
    public bool Exceeded { get; init; }
    /// <summary>The store applied the projection it was given.</summary>
    public bool Projected { get; init; }

    /// <summary>The same read as rows of <typeparamref name="TOther"/> (a variant read through its root).</summary>
    public WindowRead<TOther> As<TOther>() where TOther : class
        => new(Items.Cast<TOther>().ToArray())
        {
            Total = Total,
            IsEstimate = IsEstimate,
            CountExecution = CountExecution,
            Evidence = Evidence,
            Exceeded = Exceeded,
            Projected = Projected,
        };
}

/// <summary>The evidence of a read answered by more than one store call: each row is covered by the call that read it.</summary>
internal sealed class ContinuedReadEvidence(IReadOnlyList<IQueryReadEvidence> calls) : IQueryReadEvidence
{
    public Type EntityType => calls[0].EntityType;
    public Type KeyType => calls[0].KeyType;
    public string? Partition => calls[0].Partition;

    public bool CoversRows(IEnumerable<object> candidates)
        => candidates.All(row => calls.Any(call => call.CoversRows([row])));

    public bool IsCurrentScope() => calls.All(static call => call.IsCurrentScope());

    /// <summary>The evidence of <paramref name="calls"/>: none, the one, or all of them.</summary>
    public static IQueryReadEvidence? Of(List<IQueryReadEvidence> calls)
        => calls.Count switch
        {
            0 => null,
            1 => calls[0],
            _ => new ContinuedReadEvidence(calls.ToArray()),
        };
}
