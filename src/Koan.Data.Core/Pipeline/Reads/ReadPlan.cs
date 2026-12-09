using Koan.Core.Diagnostics;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Sorting;

namespace Koan.Data.Core.Pipeline.Reads;

/// <summary>The Entity read verbs one plan serves (READ-WINDOW §3).</summary>
internal enum ReadVerb
{
    /// <summary>An unpaged read (<c>Query</c>): an order if one is named, no take, no continuation.</summary>
    List,
    /// <summary>A numbered page: a result take at an offset.</summary>
    Page,
    /// <summary>The first row of an order the caller knows cannot tie (<c>Top</c>): a result take of one over the order as
    /// named, with no tie-break, so the store answers it from the order's own index (DATA-0167).</summary>
    Top,
    /// <summary>A keyset page: a result take of N+1 after a seek, in a <see cref="Keyset{TEntity}"/> order.</summary>
    Keyset,
    /// <summary>A stream, and every feed read like one (cascade, purge, job claims): batches, no result take.</summary>
    Stream,
    /// <summary>The count terminal: no window.</summary>
    Count,
    /// <summary>A score-ordered read (vector, native full-text, hybrid): the store judges the score; nothing seeks it.</summary>
    Ranked,
}

/// <summary>Who judges a stage of the window.</summary>
internal enum ReadJudge
{
    /// <summary>The read has no such stage.</summary>
    None,
    /// <summary>The store, inside its one call.</summary>
    Store,
    /// <summary>Koan, after the cut.</summary>
    Koan,
}

/// <summary>How a read re-enters the store after a call (READ-WINDOW §3, the continuation machine).</summary>
internal enum ReadContinuation
{
    /// <summary>One store call answers the read.</summary>
    None,
    /// <summary>Continue after the last candidate's key; end when the store returns a short batch. Where Koan judges the
    /// comparison (a stream only), each call reads the candidates whole and Koan seeks past the last row it emitted, ending
    /// when what remains fits one batch.</summary>
    Seek,
    /// <summary>Repeat the call with a larger take until the result fills or the store is exhausted; the result is approximate.</summary>
    Widen,
}

/// <summary>The Koan stages after the cut, in the one order every read runs them (READ-WINDOW §3).</summary>
internal enum KoanReadStage
{
    /// <summary>Field-transform reverse: every Koan filter sees the Entity as the application wrote it.</summary>
    Reverse,
    /// <summary>The movable scope the store could not apply (TTL not-expired).</summary>
    ScopeFilter,
    /// <summary>The caller's filter the store could not apply, and every Koan-only leaf.</summary>
    Residual,
    /// <summary>The seek and the order, judged by Koan over the candidates.</summary>
    Comparison,
    /// <summary>The caller's result take.</summary>
    Take,
    /// <summary>The load lifecycle, on the rows the caller receives.</summary>
    Load,
    /// <summary>Read evidence, on the rows the caller receives.</summary>
    Evidence,
}

/// <summary>What a store declares for the host shape: whether it has a query engine, its filter language and its window.</summary>
internal sealed record StoreReadDeclaration(bool QueryEngine, FilterSupport Filters, WindowSupport Window)
{
    /// <summary>A store with no query engine: it scans, and Koan applies every filter and the whole window.</summary>
    public static StoreReadDeclaration NoQueryEngine { get; } = new(false, FilterSupport.None, WindowSupport.None);
}

/// <summary>
/// What one read asks: its verb, its order, the caller's filter and the scope that applies to it, by class (READ-WINDOW §3).
/// The <see cref="PinnedScope"/> is the isolation scope (tenancy, soft delete, a bound scope); the <see cref="MovableScope"/>
/// is the rest (TTL not-expired). <see cref="TransformedMembers"/> are the members the store holds transformed, so a filter
/// on them is Koan's alone. <see cref="ExaminationCap"/> bounds the candidates crossing the cut, where the read is bounded.
/// </summary>
internal sealed record ReadShape(Type Entity, ReadVerb Verb)
{
    public IReadOnlyList<SortSpec> Order { get; init; } = Array.Empty<SortSpec>();
    public Filter? Filter { get; init; }
    public Filter? PinnedScope { get; init; }
    public Filter? MovableScope { get; init; }
    public IReadOnlySet<string> TransformedMembers { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public int? ExaminationCap { get; init; }
    /// <summary>Whether a Koan-only predicate the plan cannot read applies besides <see cref="Filter"/> (a variant's
    /// membership and its filter, read through its root): the plan places it after the cut, as a residual.</summary>
    public bool KoanPredicate { get; init; }
}

/// <summary>
/// One immutable read plan (card RW3): where each filter class runs, who judges the comparison and the take, how the read
/// continues, the Koan stages in their fixed order, and the one fact that explains it. It is compiled from what the store
/// declares and what the read asks, and it performs no I/O; an executor runs it and decides nothing (READ-WINDOW §3).
///
/// <para>The rules are held by the plan's shape. The comparison has one judge (rule 1): the order sent to the store is the
/// order it declares it judges, whole, with its seek; otherwise the store receives no window. A result take follows every
/// filter (rule 2): when any filter runs in Koan, the store's take is a batch inside a seek continuation, never the caller's
/// result. Work moves from store to Koan within one call (rule 3): the store's part of every filter class is applied before
/// the cut, Koan's after it.</para>
/// </summary>
internal sealed class ReadPlan
{
    private ReadPlan(ReadShape shape) => Shape = shape;

    /// <summary>The read this plan answers.</summary>
    public ReadShape Shape { get; }

    /// <summary>The order the read is answered in: total (the identity last) for a page, a keyset or a stream; the caller's
    /// order for a list; none for a count or a score-ordered read.</summary>
    public IReadOnlyList<SortSpec> Order { get; private init; } = Array.Empty<SortSpec>();

    /// <summary>The filter the store applies: the pinned scope, and the parts of the movable scope and the caller's filter it can.</summary>
    public Filter? StoreFilter { get; private init; }

    /// <summary>The movable scope Koan applies after reverse.</summary>
    public Filter? KoanScopeFilter { get; private init; }

    /// <summary>The caller's filter Koan applies after the scope: what the store cannot apply, and every Koan-only leaf.</summary>
    public Filter? KoanResidual { get; private init; }

    /// <summary>Who judges the seek and the order, as one stage.</summary>
    public ReadJudge Comparison { get; private init; }

    /// <summary>Where the judge of the comparison places null: the store's declared placement where the store judges, Koan's
    /// own (nulls low, mirrored descending) where Koan does. A seek is spelled with it, so it continues within or past the
    /// null block of a member that can hold null (owner decision O4).</summary>
    public NullPlacement Nulls { get; private init; }

    /// <summary>The seek <paramref name="key"/> as this plan's judge spells it, or null.</summary>
    public WindowSeek? Seek(WindowSeek? key) => key is null ? null : key with { Nulls = Nulls };

    /// <summary>Who takes the caller's result: the store in its one call, or Koan after every filter. None for a list, a
    /// stream or a count.</summary>
    public ReadJudge ResultTake { get; private init; }

    /// <summary>The take the store applies, if any: the caller's result, or one batch of a continuation.</summary>
    public WindowTake? StoreTake { get; private init; }

    /// <summary>How the read re-enters the store.</summary>
    public ReadContinuation Continuation { get; private init; }

    /// <summary>Who counts, for the count terminal.</summary>
    public ReadJudge CountJudge { get; private init; }

    /// <summary>The bound on candidates crossing the cut (<c>maxCandidates</c>); a property of the cut, not of the window.</summary>
    public int? ExaminationCap { get; private init; }

    /// <summary>The Koan stages this read runs, in their fixed order.</summary>
    public IReadOnlyList<KoanReadStage> KoanStages { get; private init; } = Array.Empty<KoanReadStage>();

    /// <summary>Why the read is refused, or null. A pinned filter the store cannot apply is refused: it is required by nature.</summary>
    public string? Refusal { get; private init; }

    /// <summary>Whether a bounded read answers from its candidates read whole: in one store call, or (a stream Koan seeks) in
    /// every call of its continuation.</summary>
    public bool ReadsWhole => Refusal is null &&
                              Shape.Verb is ReadVerb.Page or ReadVerb.Keyset or ReadVerb.Stream or ReadVerb.Top &&
                              StoreTake is null;

    /// <summary>Compile the plan for <paramref name="shape"/> against <paramref name="store"/>'s declaration.</summary>
    public static ReadPlan Compile(ReadShape shape, StoreReadDeclaration store)
    {
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(store);
        var entity = shape.Entity;

        // Filter classes. A caller conjunct that holds a counterpart is pinned (it needs the complete predicate natively);
        // one that names a member the store holds transformed is Koan-only; the rest is movable.
        Filter? pinnedCaller = null, koanOnly = null, movableCaller = null;
        foreach (var conjunct in Conjuncts(shape.Filter))
        {
            if (Filter.HasCounterpart(conjunct)) pinnedCaller = Filter.And(pinnedCaller, conjunct);
            else if (Names(conjunct, shape.TransformedMembers)) koanOnly = Filter.And(koanOnly, conjunct);
            else movableCaller = Filter.And(movableCaller, conjunct);
        }
        // Order: total wherever a window takes or continues from a key.
        var order = shape.Verb switch
        {
            ReadVerb.Page or ReadVerb.Keyset or ReadVerb.Stream => TotalOrder.Of(entity, shape.Order),
            ReadVerb.List or ReadVerb.Top => shape.Order,
            _ => Array.Empty<SortSpec>(),
        };

        var pinned = Filter.And(shape.PinnedScope, pinnedCaller);
        if (pinned is not null && (!store.QueryEngine || FilterSplitter.Split(pinned, store.Filters, entity).Residual is not null))
            return new ReadPlan(shape)
            {
                Refusal = $"The store cannot apply the pinned filter of a {entity.Name} read (an isolation scope or a counterpart), " +
                          "and a pinned filter is never applied after the cut: route the Entity to a store that applies it.",
                Order = order,
                ExaminationCap = shape.ExaminationCap,
            };

        var (storeScope, koanScope) = Split(shape.MovableScope, store, entity);
        var (storeCaller, koanCaller) = Split(movableCaller, store, entity);
        var storeFilter = Filter.And(pinned, Filter.And(storeScope, storeCaller));
        var koanResidual = Filter.And(koanCaller, koanOnly);
        var koanFilters = koanScope is not null || koanResidual is not null || shape.KoanPredicate;

        // The comparison has one judge: the store, for an order it declares whole, its null placement included wherever
        // a seek can cross a member that holds null (a keyset, a stream, a page that continues by seek); Koan otherwise.
        var seekMeetsNull = NullSegmented(order) && shape.Verb switch
        {
            ReadVerb.Keyset or ReadVerb.Stream => true,
            ReadVerb.Page => koanFilters,
            _ => false,
        };
        var comparison = shape.Verb switch
        {
            ReadVerb.Count => ReadJudge.None,
            ReadVerb.Ranked => ReadJudge.Store,
            _ when order.Count == 0 => ReadJudge.None,
            _ when store.QueryEngine && store.Window.Judges(order) &&
                   !(seekMeetsNull && store.Window.Nulls == NullPlacement.Undeclared) => ReadJudge.Store,
            _ => ReadJudge.Koan,
        };

        ReadJudge resultTake = ReadJudge.None, countJudge = ReadJudge.None;
        WindowTake? storeTake = null;
        var continuation = ReadContinuation.None;
        switch (shape.Verb)
        {
            case ReadVerb.Top when comparison == ReadJudge.Store:
                // One row over an order that cannot tie: the store takes it, or reads in its order for Koan to take it.
                resultTake = koanFilters ? ReadJudge.Koan : ReadJudge.Store;
                storeTake = koanFilters ? null : WindowTake.Result;
                break;
            case ReadVerb.Page or ReadVerb.Keyset when comparison == ReadJudge.Store:
                // A result take follows every filter: with a Koan filter the store takes batches and the read seeks on.
                // The seek is the stream's: an order with a collection or aggregate term has no value to continue from, so
                // it is read once in the store's order and Koan takes the result from those candidates.
                var seeks = koanFilters && Seeks(entity, order);
                resultTake = koanFilters ? ReadJudge.Koan : ReadJudge.Store;
                storeTake = !koanFilters ? WindowTake.Result : seeks ? WindowTake.Batch : null;
                continuation = seeks ? ReadContinuation.Seek : ReadContinuation.None;
                break;
            case ReadVerb.Page or ReadVerb.Keyset or ReadVerb.Top:
                resultTake = ReadJudge.Koan;
                break;
            case ReadVerb.Stream when comparison == ReadJudge.Store && Seeks(entity, order):
                storeTake = WindowTake.Batch;
                continuation = ReadContinuation.Seek;
                break;
            case ReadVerb.Stream when comparison == ReadJudge.Koan && Seeks(entity, order):
                // Koan judges: every call of the continuation reads the candidates whole, without the seek, and Koan seeks
                // past the last row it emitted, orders and takes the batch (READ-WINDOW §3: correct, a whole read per call).
                // A row deleted ahead of the read is gone from the next call, and one inserted ahead is in it.
                continuation = ReadContinuation.Seek;
                break;
            case ReadVerb.Ranked:
                resultTake = koanFilters ? ReadJudge.Koan : ReadJudge.Store;
                storeTake = koanFilters ? WindowTake.Batch : WindowTake.Result;
                continuation = koanFilters ? ReadContinuation.Widen : ReadContinuation.None;
                break;
            case ReadVerb.Count:
                countJudge = store.QueryEngine && !koanFilters ? ReadJudge.Store : ReadJudge.Koan;
                break;
        }

        var stages = new List<KoanReadStage>(7);
        var rows = shape.Verb != ReadVerb.Count;
        if (shape.TransformedMembers.Count > 0 && (rows || koanFilters)) stages.Add(KoanReadStage.Reverse);
        if (koanScope is not null) stages.Add(KoanReadStage.ScopeFilter);
        if (koanResidual is not null || shape.KoanPredicate) stages.Add(KoanReadStage.Residual);
        if (comparison == ReadJudge.Koan) stages.Add(KoanReadStage.Comparison);
        if (resultTake == ReadJudge.Koan) stages.Add(KoanReadStage.Take);
        if (rows)
        {
            stages.Add(KoanReadStage.Load);
            stages.Add(KoanReadStage.Evidence);
        }

        return new ReadPlan(shape)
        {
            Order = order,
            StoreFilter = storeFilter,
            KoanScopeFilter = koanScope,
            KoanResidual = koanResidual,
            Comparison = comparison,
            Nulls = comparison == ReadJudge.Store ? store.Window.Nulls : NullPlacement.Low,
            ResultTake = resultTake,
            StoreTake = storeTake,
            Continuation = continuation,
            CountJudge = countJudge,
            ExaminationCap = shape.ExaminationCap,
            KoanStages = stages.AsReadOnly(),
        };
    }

    /// <summary>
    /// The one fact for this read: where the comparison and the take were judged. Its code is the read plan's own and its
    /// subject names the Entity, the verb and the order, so no other fact, and no other read shape, overwrites it (R82).
    /// </summary>
    public KoanFactDescriptor Fact(string provider)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        var entity = Shape.Entity.FullName ?? Shape.Entity.Name;
        var verb = Shape.Verb.ToString().ToLowerInvariant();
        var subject = Order.Count == 0
            ? $"read:{entity}:{verb}"
            : $"read:{entity}:{verb}:{string.Join(',', Order.Select(static term => term.ToCanonicalString()))}";
        if (Refusal is not null)
            return new KoanFactDescriptor(Infrastructure.Constants.Diagnostics.Codes.ReadPlan, KoanFactKind.Capability,
                KoanFactState.Rejected, subject, $"Refused a {verb} of {Shape.Entity.Name}: {Refusal}", Infrastructure.Constants.Diagnostics.Reasons.ReadRefused,
                "Route the Entity to a store that applies its isolation scope and counterpart filters.",
                "Koan.Data.Core.Pipeline.Reads", $"{provider}:{entity}");

        var koanJudged = Comparison == ReadJudge.Koan || CountJudge == ReadJudge.Koan || ReadsWhole;
        return new KoanFactDescriptor(Infrastructure.Constants.Diagnostics.Codes.ReadPlan, KoanFactKind.Capability,
            KoanFactState.Selected, subject, Describe(provider), koanJudged
                ? Infrastructure.Constants.Diagnostics.Reasons.KoanJudgedRead
                : Infrastructure.Constants.Diagnostics.Reasons.StoreJudgedRead,
            koanJudged
                ? Comparison == ReadJudge.Store
                    ? StableIdentity
                        ? "Order by a member that holds one value per row to read in bounded batches: a collection or aggregate term has no value a seek continues from."
                        : "Key the Entity by a string, Guid, int or long to read it in bounded batches."
                    : "Route the Entity to a store that judges this order's window, or order by members it compares, to bound the read."
                : null,
            "Koan.Data.Core.Pipeline.Reads", $"{provider}:{entity}");
    }

    private string Describe(string provider)
    {
        var verb = Shape.Verb.ToString().ToLowerInvariant();
        var text = $"A {verb} of {Shape.Entity.Name} on {provider}";
        if (Order.Count > 0) text += $" in order {string.Join(", ", Order.Select(static term => term.ToCanonicalString()))}";
        text += Comparison switch
        {
            ReadJudge.Store => ": the store judges the comparison",
            ReadJudge.Koan => ": Koan judges the comparison over the candidates the store's filter returns",
            _ => ": no order is judged",
        };
        text += ResultTake switch
        {
            ReadJudge.Store => ", and the store takes the result",
            ReadJudge.Koan => ", and Koan takes the result after every filter",
            _ => string.Empty,
        };
        if (CountJudge != ReadJudge.None) text += CountJudge == ReadJudge.Store ? ", and the store counts" : ", and Koan counts the candidates";
        if (KoanScopeFilter is not null || KoanResidual is not null || Shape.KoanPredicate) text += "; Koan applies the filter the store cannot";
        text += Continuation switch
        {
            ReadContinuation.Seek when Comparison == ReadJudge.Koan => "; the read continues by Koan's seek, reading the candidates whole for each batch",
            ReadContinuation.Seek => "; the read continues by seek in store batches",
            ReadContinuation.Widen => "; the read widens its take until it fills, and is approximate",
            _ => !ReadsWhole ? string.Empty
                : Comparison == ReadJudge.Koan ? "; the candidates are read whole in one call"
                : StableIdentity ? "; the candidates are read whole in one call, in the store's order, since a collection or aggregate term has no value a seek continues from"
                : $"; the candidates are read whole in one call, in the store's order, since a {IdentityType.Name} identity has no order every store applies alike",
        };
        return text + ".";
    }

    private Type IdentityType => Model.EntityDescriptor.For(Shape.Entity).Identity.Property.PropertyType;

    private bool StableIdentity => TotalOrder.IsProviderStableIdentifierType(IdentityType);

    // Whether a read in this order continues by seek (card RW7, R79): over an identity whose order every store applies
    // alike, with one value per row for every member. A member that can hold null continues through its null segment by
    // the judge's placement. A collection or aggregate term has no value a seek can compare in the store's filter (the
    // store orders by a value it computes per row), and a numbered continuation would skip or repeat rows under writes,
    // so such an order is read once in the store's order: served, and said by the read's fact (ruling of card RW7).
    private static bool Seeks(Type entity, IReadOnlyList<SortSpec> order)
    {
        if (!TotalOrder.IsProviderStableIdentifierType(Model.EntityDescriptor.For(entity).Identity.Property.PropertyType))
            return false;
        for (var index = 0; index < order.Count - 1; index++)
            if (order[index].Path.TraversesCollection || order[index].Aggregation != SortAggregation.None) return false;
        return true;
    }

    // Whether a seek over this total order can meet a null: a member before the identity can hold one.
    private static bool NullSegmented(IReadOnlyList<SortSpec> order)
    {
        for (var index = 0; index < order.Count - 1; index++)
            if (WindowSeek.CanHoldNull(order[index].Path)) return true;
        return false;
    }

    private static (Filter? Store, Filter? Koan) Split(Filter? filter, StoreReadDeclaration store, Type entity)
    {
        if (filter is null) return (null, null);
        if (!store.QueryEngine) return (null, filter);
        var split = FilterSplitter.Split(filter, store.Filters, entity);
        return (split.Pushable, split.Residual);
    }

    private static IEnumerable<Filter> Conjuncts(Filter? filter) => filter switch
    {
        null => [],
        AllOf all => all.Operands,
        _ => [filter],
    };

    private static bool Names(Filter filter, IReadOnlySet<string> members) => members.Count > 0 && filter switch
    {
        FieldFilter field => members.Contains(field.Field.Segments[0]),
        AllOf all => all.Operands.Any(operand => Names(operand, members)),
        AnyOf any => any.Operands.Any(operand => Names(operand, members)),
        Not not => Names(not.Operand, members),
        _ => false,
    };
}
