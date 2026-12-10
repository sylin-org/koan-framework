using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Web.Endpoints;
using Koan.Web.Hooks;
using Koan.Web.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.Authorization;

/// <summary>
/// SEC-0043: a caller admitted by the entity gate for one action on <typeparamref name="TEntity"/>. Only the gate issues
/// one. It carries the caller, the action, the row filter the Entity declares for that action, the stamps a write applies,
/// and the caller's field projection, and it offers the reads and writes a projection needs with all of them already
/// folded in, so a projection never composes a filter with a constraint itself.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Reads (<see cref="Get"/>, <see cref="Query"/>, <see cref="Count"/>, <see cref="Search"/>, <see cref="Observe"/>)
/// see what the entity routes see: the Entity's read constraint and the request-option hooks. A caller filter or sort may
/// name only fields the caller may read.</item>
/// <item>Writes (<see cref="Upsert"/>, <see cref="Remove"/>) reach only a row the caller may read and the action's own
/// constraint admits, stamp what the Entity stamps, and refuse a field the caller may not write. They run no model hooks
/// and record no mutation audit: those belong to the shared entity endpoint.</item>
/// <item>A domain verb or transition rule that declares its own access narrows the admission through
/// <see cref="Narrow"/>; it never widens it.</item>
/// </list>
/// </remarks>
public sealed class Admitted<TEntity>
    where TEntity : class, IEntity
{
    private readonly EntityRequestContext _context;
    private readonly IAuthorize? _authorize;
    private IAdmittedStore<TEntity>? _store;
    private Task<AdmittedRows>? _scope;

    internal Admitted(EntityRequestContext context, IAuthorize? authorize, string action)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _authorize = authorize;
        Action = action;
    }

    /// <summary>The admitted caller, as the gate judged it (origin stamped).</summary>
    public ClaimsPrincipal Caller => _context.User;

    /// <summary>The admitted action (<see cref="EntityAuthorizeActions"/>, or a custom verb's action).</summary>
    public string Action { get; }

    /// <summary>
    /// The row filter the Entity declares for the action, or <c>null</c> for every row: for a read, its read constraint;
    /// for a write, its update constraint with the read constraint as a floor; for a removal, its delete constraint, else
    /// its read constraint (SEC-0013).
    /// </summary>
    public Filter? Rows
        => Is(EntityAuthorizeActions.Write) ? Filter.And(Constraint(AccessAction.Update)?.Filter, ReadFloor)
            : Is(EntityAuthorizeActions.Remove) ? RemoveBound
            : ReadFloor;

    /// <summary>The caller's field projection: what it may read and write. A projection serializes its output through
    /// <see cref="FieldAccess.CreateSerializerOptions"/>.</summary>
    public FieldAccess Fields => _context.FieldAccess ?? throw new InvalidOperationException(
        $"This admission of {typeof(TEntity).Name} carries no prepared field projection. Obtain the admission from IEntityGate.Admit; the shared entity endpoint prepares fields per operation.");

    internal EntityRequestContext Context => _context;

    /// <summary>The Entity's access realization bound to the caller, or <c>null</c> when it declares none.</summary>
    internal EntityAccess<TEntity>? Accessor => EntityAccess<TEntity>.For(_context);

    /// <summary>The constraint (row filter and stamps) the Entity declares for <paramref name="action"/>, or <c>null</c>.</summary>
    internal AccessFilter<TEntity>? Constraint(AccessAction action) => Accessor?.Constraint(action);

    /// <summary>The read constraint: the floor every write and removal of this caller stays within.</summary>
    internal Filter? ReadFloor => Constraint(AccessAction.Read)?.Filter;

    /// <summary>The delete constraint, else the read constraint (SEC-0013).</summary>
    internal Filter? RemoveBound => Constraint(AccessAction.Delete)?.Filter ?? ReadFloor;

    /// <summary>Whether <paramref name="row"/> lies within <paramref name="bound"/>: in memory for a row predicate, by one
    /// bounded read for a counterpart predicate.</summary>
    internal Task<bool> Within(TEntity row, Filter? bound, CancellationToken ct)
        => bound is null ? Task.FromResult(true)
            : !Filter.HasCounterpart(bound) ? Task.FromResult(InMemoryFilterEvaluator.Compile<TEntity>(bound)(row))
            : Store.Contains(row, bound, ct);

    private bool Is(string action) => string.Equals(Action, action, StringComparison.OrdinalIgnoreCase);

    private IAdmittedStore<TEntity> Store
        => _store ??= EntityOperations.For(typeof(TEntity)).Accept(new StoreOf());

    /// <summary>
    /// Whether the caller reaches <paramref name="row"/> under this admission: for a read, through what the read verbs see;
    /// otherwise through <see cref="Rows"/>. A change stream asks this of each change before it sends one.
    /// </summary>
    public async Task<bool> Reaches(TEntity row, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!Is(EntityAuthorizeActions.Read)) return await Within(row, Rows, ct).ConfigureAwait(false);
        var scope = await Scope().ConfigureAwait(false);
        return scope.Open && await Within(row, scope.Filter, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Narrows this admission by a domain verb's or transition's own declared access (SEC-0043 §5): the verb is judged in
    /// addition to the entity gate, never instead of it. Answers this admission, or the verb's refusal.
    /// </summary>
    public async Task<Admission<TEntity>> Narrow(MethodInfo verb, IReadOnlyDictionary<string, object?>? resource = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(verb);
        return await EntityAuthorization.Decide(_authorize, Caller, Action, verb, resource, ct).ConfigureAwait(false) is { } refused
            ? Admission<TEntity>.Refuse(refused)
            : Admission<TEntity>.Admit(this);
    }

    /// <summary>
    /// Runs the ladder again for the same caller and action, as if newly asked: a long-lived projection (a change stream)
    /// re-admits on an interval so a revoked caller stops receiving. Answers the fresh admission or the refusal.
    /// </summary>
    public Task<Admission<TEntity>> Readmit(CancellationToken ct = default)
    {
        var builder = _context.Services.GetService<EntityRequestContextBuilder>() ?? new EntityRequestContextBuilder(_context.Services);
        var fresh = builder.Build(new QueryOptions(), ct, httpContext: null, user: Caller);
        return EntityGate.Issue<TEntity>(fresh, _authorize, Action, prepareFields: true);
    }

    /// <summary>The row of <paramref name="id"/>, or <c>null</c> when it does not exist or the caller cannot read it.</summary>
    public async Task<TEntity?> Get(object id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(id);
        var scope = await Scope().ConfigureAwait(false);
        return scope.Open ? await Store.Get(id, scope.Filter, ct).ConfigureAwait(false) : null;
    }

    /// <summary>
    /// The rows of <paramref name="query"/> the caller can read. Its filter and sort may name only fields the caller may
    /// read (an <see cref="UnauthorizedAccessException"/> names the field otherwise).
    /// </summary>
    public async Task<IReadOnlyList<TEntity>> Query(QueryDefinition? query = null, CancellationToken ct = default)
    {
        var bounded = await Bounded(query).ConfigureAwait(false);
        return bounded is null ? Array.Empty<TEntity>() : await Store.Query(bounded, ct).ConfigureAwait(false);
    }

    /// <summary>How many rows of <paramref name="query"/> the caller can read.</summary>
    public async Task<long> Count(QueryDefinition? query = null, CancellationToken ct = default)
    {
        var bounded = await Bounded(query).ConfigureAwait(false);
        return bounded is null ? 0 : await Store.Count(bounded, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Search hits the caller can read: the semantic provider where it serves the Entity, else the lexical one. The read
    /// bound is handed to the provider before Top-K and held again on every hit. No provider: no hits.
    /// </summary>
    public async Task<IReadOnlyList<EntitySearchHit>> Search(string text, int topK, double? minScore = null,
        string? partition = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        var scope = await Scope().ConfigureAwait(false);
        if (!scope.Open) return [];
        var services = _context.Services;
        var visible = new List<EntitySearchHit>();
        if (services.GetService<IEntitySemanticSearchProvider>() is { } semantic && semantic.CanSearch(typeof(TEntity)))
        {
            foreach (var hit in await semantic.Search(typeof(TEntity), text, topK, minScore, scope.Filter, ct).ConfigureAwait(false))
                if (hit.Entity is TEntity row && await Within(row, scope.Filter, ct).ConfigureAwait(false))
                    visible.Add(new EntitySearchHit(row, hit.Score));
            return visible;
        }
        if (services.GetService<IEntitySearchProvider>() is { } lexical && lexical.CanSearch(typeof(TEntity))
            && EntityDescriptor.For(typeof(TEntity)).Search is not null)
        {
            // A snippet is text of a searched member; it leaves only when the caller may read every member searched, since the
            // provider does not say which member matched.
            var snippetsReadable = SearchedMembersReadable();
            foreach (var hit in await lexical.Search(typeof(TEntity), text, topK, minScore, scope.Filter, partition, ct).ConfigureAwait(false))
                if (hit.Entity is TEntity row && await Within(row, scope.Filter, ct).ConfigureAwait(false))
                    visible.Add(snippetsReadable ? hit : new EntitySearchHit(row, hit.Score));
        }
        return visible;
    }

    private bool SearchedMembersReadable()
    {
        var fields = EntityDescriptor.For(typeof(TEntity)).Search?.Fields;
        if (fields is null) return true;
        var access = Fields;
        try
        {
            foreach (var field in fields)
                if (!access.CanRead(field.Property)) return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Writes <paramref name="model"/> as a write admission: an existing row only when the caller may read it and the update
    /// constraint admits it, with the Entity's stamps applied, and only fields the caller may write. Server-owned members
    /// (SEC-0044) keep the stored value. Answers the saved row, or the refusal.
    /// </summary>
    public async Task<Outcome<TEntity>> Upsert(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        Require(EntityAuthorizeActions.Write, nameof(Upsert));
        var stored = await Store.Stored(model, ct).ConfigureAwait(false);
        if (stored is not null)
        {
            var update = Constraint(AccessAction.Update);
            if (!await Within(stored, update?.Filter, ct).ConfigureAwait(false)
                || !await Within(stored, ReadFloor, ct).ConfigureAwait(false))
                return new Outcome<TEntity>.Refused(Reason.Absent(Koan.Web.Controllers.Answers.Nothing));
            update?.ApplyStamps(model);
        }
        else
        {
            Constraint(AccessAction.Create)?.ApplyStamps(model);
        }

        try
        {
            var fields = Fields;
            fields.DemandReplacement();
            if (fields.HasServerOwned) fields.DemandServerOwned(model, stored);
        }
        catch (UnauthorizedAccessException denied)
        {
            return new Outcome<TEntity>.Refused(Reason.Gated(KoanWebConstants.Codes.FieldAccess.Denied, denied.Message));
        }

        return new Outcome<TEntity>.Done(await Store.Upsert(model, ct).ConfigureAwait(false));
    }

    /// <summary>Removes the row of <paramref name="id"/> as a removal admission, only within the removal bound. Answers
    /// whether a row was removed; a row the caller cannot reach is absent to it.</summary>
    public Task<bool> Remove(object id, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(id);
        Require(EntityAuthorizeActions.Remove, nameof(Remove));
        return Store.Remove(id, RemoveBound, ct);
    }

    /// <summary>
    /// Passes on each change of <paramref name="changes"/> the caller reaches, re-admitting every
    /// <paramref name="readmitEvery"/>: the stream ends at the first refusal, so a caller whose access was revoked stops
    /// receiving within one interval rather than at the end of the connection.
    /// </summary>
    public async IAsyncEnumerable<TEntity> Observe(IAsyncEnumerable<TEntity> changes, TimeSpan readmitEvery,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (readmitEvery <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(readmitEvery), "A change stream re-admits on a positive interval, for example TimeSpan.FromMinutes(1).");
        var current = this;
        var since = Stopwatch.GetTimestamp();
        await foreach (var change in changes.WithCancellation(ct).ConfigureAwait(false))
        {
            if (Stopwatch.GetElapsedTime(since) >= readmitEvery)
            {
                if ((await current.Readmit(ct).ConfigureAwait(false)).Admitted is not { } renewed) yield break;
                current = renewed;
                since = Stopwatch.GetTimestamp();
            }
            if (change is not null && await current.Reaches(change, ct).ConfigureAwait(false)) yield return change;
        }
    }

    private void Require(string action, string verb)
    {
        if (!Is(action))
            throw new InvalidOperationException(
                $"{verb} needs an admission for '{action}', and this one is for '{Action}'. Ask IEntityGate.Admit<{typeof(TEntity).Name}>(caller, \"{action}\", ct).");
    }

    private async Task<QueryDefinition?> Bounded(QueryDefinition? query)
    {
        query ??= QueryDefinition.All;
        var fields = Fields;
        fields.DemandFilter(query.Filter);
        foreach (var sort in query.Sort) fields.DemandReadPath(sort.Path.DotPath);
        var scope = await Scope().ConfigureAwait(false);
        return scope.Open ? query.Where(Filter.And(query.Filter, scope.Filter)) : null;
    }

    /// <summary>
    /// The rows this caller's reads see, for a projection that runs its own bounded read (relationship fan-out, an
    /// aggregate) and cannot use <see cref="Query"/>: the request-option hooks' filter with the Entity's read constraint.
    /// Closed means a hook ended the request and there is nothing to read. Built once per admission.
    /// </summary>
    public Task<AdmittedRows> ReadScope() => _scope ??= BuildScope();

    private Task<AdmittedRows> Scope() => ReadScope();

    // What the read verbs see: the request-option hooks (which hold the Entity's read constraint, WEB-0068), with the read
    // constraint held again in case a replaced pipeline omits it. A hook that ends the request leaves nothing to read.
    private async Task<AdmittedRows> BuildScope()
    {
        var options = new QueryOptions();
        if (_context.Services.GetService<IEntityHookPipeline<TEntity>>() is { } pipeline
            && !await pipeline.BuildOptions(pipeline.CreateContext(_context), options).ConfigureAwait(false))
            return new AdmittedRows(false, null);
        return new AdmittedRows(true, Filter.Snapshot(Filter.And(options.Filter, ReadFloor)));
    }

    private sealed class StoreOf : IEntityKeyVisitor<IAdmittedStore<TEntity>>
    {
        public IAdmittedStore<TEntity> Visit<TShaped, TKey>()
            where TShaped : class, IEntity<TKey>
            where TKey : notnull
            // TShaped is TEntity: the shape visits its own Entity type, so the cast is an identity conversion.
            => (IAdmittedStore<TEntity>)(object)AdmittedStore<TShaped, TKey>.Instance;
    }
}

/// <summary>The rows an admitted caller's reads see: closed (nothing), or open under <paramref name="Filter"/> (<c>null</c> for every row).</summary>
public readonly record struct AdmittedRows(bool Open, Filter? Filter);
