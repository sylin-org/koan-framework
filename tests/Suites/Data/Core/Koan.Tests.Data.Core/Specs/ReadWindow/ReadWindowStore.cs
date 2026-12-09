using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Sorting;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// One host over the read-window fake store with one posture (READ-WINDOW, card RW1). A store's posture is what it is for
/// the host shape, and what it declares compiles once per host, so each posture is one host: <c>filterSupport</c> is its
/// filter declaration; <c>orders</c> and <c>boundedPaging</c> make its window declaration (card RW2: it judges an order's
/// window, the comparison and the take, only when it both orders and pages, and compares the seek's members); and
/// <c>caseInsensitive</c> is its collation, which compares and orders strings ignoring case where Koan compares ordinally;
/// <c>nulls</c> is where it places null when it orders, and what it declares (owner decision O4, card RW7). A test
/// resets only the rows, never the posture. A posture that needs more of the host (a lifecycle hook, a field transform, a
/// vector store) extends <see cref="Configure"/>.
/// </summary>
public abstract class ReadWindowHost(
    FilterSupport filterSupport,
    bool boundedPaging = true,
    bool orders = true,
    bool caseInsensitive = false,
    NullPlacement nulls = NullPlacement.Low) : IAsyncLifetime, IKoanHostFixture
{
    private readonly ConcurrentDictionary<Type, object> _rows = new();

    internal IntegrationHost Host { get; private set; } = null!;

    public IServiceProvider? Services => Host?.Services;

    /// <summary>The rows and the honest behaviour of the store that holds <typeparamref name="TEntity"/> in this host.</summary>
    internal WindowRows<TEntity> Rows<TEntity>() where TEntity : class
        => (WindowRows<TEntity>)_rows.GetOrAdd(typeof(TEntity), _ => new WindowRows<TEntity>(filterSupport, boundedPaging, orders, caseInsensitive, nulls));

    /// <summary>The runtime facts this host has recorded.</summary>
    internal IReadOnlyList<KoanFact> Facts
        => Host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts;

    protected virtual void Configure(IntegrationHostBuilderSettings settings) { }

    public async ValueTask InitializeAsync()
    {
        var settings = new IntegrationHostBuilderSettings();
        Configure(settings);
        var builder = KoanIntegrationHost.Configure()
            .WithEnvironment("Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", ReadWindowStoreFactory.ProviderId);
        foreach (var (key, value) in settings.Settings)
            builder = builder.WithSetting(key, value);
        Host = await builder
            .ConfigureServices(services =>
            {
                settings.BeforeKoan?.Invoke(services);
                services.AddKoan(() => settings.WhileComposing?.Invoke());
                services.AddSingleton<IDataStoreFactory>(new ReadWindowStoreFactory(this));
                settings.AfterKoan?.Invoke(services);
            })
            .Start();
    }

    public async ValueTask DisposeAsync()
    {
        if (Host is not null) await Host.DisposeAsync();
    }

    /// <summary>What a posture adds to its host: settings, and services before and after <c>AddKoan()</c>.</summary>
    public sealed class IntegrationHostBuilderSettings
    {
        public Dictionary<string, string> Settings { get; } = new(StringComparer.Ordinal);
        public Action<IServiceCollection>? BeforeKoan { get; set; }
        /// <summary>Host-composed declarations (an Entity's lifecycle), made while <c>AddKoan()</c> composes.</summary>
        public Action? WhileComposing { get; set; }
        public Action<IServiceCollection>? AfterKoan { get; set; }
    }
}

/// <summary>A store that pushes every operator, the counterpart included, and pages in its store.</summary>
public class FullWindowHost() : ReadWindowHost(FilterSupport.Full with { SupportsSameIdIn = true });

/// <summary>A store that compares numbers in its store and nothing else (Chroma's posture): a comparison on a date is
/// left to Koan, while an integral identity or sequence seeks in the store.</summary>
public sealed class NumericRangeWindowHost() : ReadWindowHost(FilterSupport.Full with { NumericRangeOnly = true });

/// <summary>A store that declares it cannot take a page: it returns its candidates whole.</summary>
public sealed class UnpagedWindowHost() : ReadWindowHost(FilterSupport.Full with { SupportsSameIdIn = true }, boundedPaging: false);

/// <summary>A store that applies every operator, but not on a nested path.</summary>
public sealed class FlatFilterWindowHost() : ReadWindowHost(FlatFilter.Support);

/// <summary>The flat-filter store whose collation compares and orders strings ignoring case, and which orders.</summary>
public sealed class CollatingWindowHost() : ReadWindowHost(FlatFilter.Support, caseInsensitive: true);

/// <summary>The flat-filter store whose collation compares strings ignoring case, and which does not order: it returns
/// its candidates in its own order.</summary>
public sealed class UnorderedCollatingWindowHost() : ReadWindowHost(FlatFilter.Support, orders: false, caseInsensitive: true);

/// <summary>A store that pushes every operator and orders null after every value ascending, and declares it (card RW7).</summary>
public sealed class NullsHighWindowHost() : ReadWindowHost(FilterSupport.Full with { SupportsSameIdIn = true }, nulls: NullPlacement.High);

/// <summary>A store that pushes every operator and orders, but declares no null placement: Koan judges an order whose seek
/// can meet a null (card RW7).</summary>
public sealed class UndeclaredNullsWindowHost() : ReadWindowHost(FilterSupport.Full with { SupportsSameIdIn = true }, nulls: NullPlacement.Undeclared);

internal static class FlatFilter
{
    public static FilterSupport Support { get; } = FilterSupport.Of(
        Enum.GetValues<FilterOperator>(), Enum.GetValues<FilterOperator>(), nestedPaths: false);
}

/// <summary>A store that pages and orders but applies no comparison operator.</summary>
public sealed class UncomparingWindowHost() : ReadWindowHost(FilterSupport.Of(
    Enum.GetValues<FilterOperator>().Except([FilterOperator.Gt, FilterOperator.Gte, FilterOperator.Lt, FilterOperator.Lte]),
    Enum.GetValues<FilterOperator>()));

internal sealed class ReadWindowStoreFactory(ReadWindowHost host) : IDataStoreFactory
{
    public const string ProviderId = "read-window";

    public string Provider => ProviderId;

    public StoreProfile Profile { get; } = new(memoryResident: true);

    public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var rows = host.Rows<TEntity>();
        return typeof(TEntity).GetProperties().Any(property => property.IsDefined(typeof(Koan.Data.Abstractions.Annotations.SearchableAttribute)))
            ? new LexicalWindowStore<TEntity, TKey>(rows)
            : new WindowStore<TEntity, TKey>(rows);
    }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services)
        => new()
        {
            Style = StorageNamingStyle.EntityType,
            PartitionSeparator = '#',
            Partition = PartitionTokenPolicy.Default
        };
}

/// <summary>
/// The rows and the posture of one fake store. The posture is the host's (see <see cref="ReadWindowHost"/>); a test
/// resets only the rows. It applies the part of a filter its declaration covers and leaves the rest, which is the
/// contract the pipeline relies on when it finishes a scope the store cannot push. Like a store that serializes, it keeps
/// its own copy of each row and hands out copies, so what Koan does to a row it reads (a reverse transform) never
/// changes what is stored.
/// </summary>
internal sealed class WindowRows<TEntity>(FilterSupport support, bool boundedPaging, bool orders, bool caseInsensitive, NullPlacement nulls)
    where TEntity : class
{
    /// <summary>Where the store places null when it orders, and what it declares; an undeclared store orders nulls low.</summary>
    public NullPlacement Nulls { get; } = nulls;
    public FilterSupport Support { get; } = support;
    public bool BoundedPaging { get; } = boundedPaging;
    public bool Orders { get; } = orders;
    public bool CaseInsensitive { get; } = caseInsensitive;
    public List<TEntity> Items { get; private set; } = [];
    public List<QueryDefinition> QueryCalls { get; } = [];
    public int CountCalls { get; set; }

    public void Reset(IEnumerable<TEntity> items)
    {
        Items = items.Select(Copy).ToList();
        QueryCalls.Clear();
        CountCalls = 0;
    }

    /// <summary>A row as a store that serializes it holds it or reads it back: a value of its own, of the type it was written as.</summary>
    public static TEntity Copy(TEntity entity)
        => (TEntity)System.Text.Json.JsonSerializer.Deserialize(System.Text.Json.JsonSerializer.Serialize(entity, entity.GetType()), entity.GetType())!;
}

internal sealed record WindowCounterpartTarget(Type Entity, string Container) : CounterpartQueryTarget(Entity);

internal class WindowStore<TEntity, TKey>(WindowRows<TEntity> rows)
    : IDataStore<TEntity, TKey>, IStoreQuery<TEntity, TKey>, ICounterpartQueryRepository
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    protected WindowRows<TEntity> Rows { get; } = rows;

    public FilterSupport FilterSupport => Rows.Support;
    public FilterExecutionProfile FilterExecution { get; } = new(FilterExecutionKind.Native, SupportsBoundedCandidates: true);
    public WindowSupport Window { get; } = new(order =>
        rows.Orders && rows.BoundedPaging && StoreWindow.Compares(order, rows.Support, typeof(TEntity)), rows.Nulls);

    public CounterpartQueryTarget BindCounterpartTarget(ContainerName container)
        => new WindowCounterpartTarget(typeof(TEntity), container.Value);

    public Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, ContainerName container, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Rows.QueryCalls.Add(query);

        // The window arrives only for an order this store declared it judges, and it applies the whole of it: the seek in
        // its own collation, the order, the take.
        var windowed = query.HasWindow;
        var selected = Select(windowed ? StoreWindow.FilterWithSeek(query) : query.Filter).ToList();
        IReadOnlyList<TEntity> ordered = !windowed || !query.HasSort
            ? selected
            : Rows.CaseInsensitive || Rows.Nulls == NullPlacement.High ? SortInCollation(selected, query.Sort) : InMemorySorter.Apply(selected, query.Sort);
        IReadOnlyList<TEntity> page = (windowed && query.HasPagination
            ? ordered.Skip(query.EffectiveOffset()).Take(query.EffectivePageSize())
            : ordered).Select(WindowRows<TEntity>.Copy).ToList();

        return Task.FromResult(new RepositoryQueryResult<TEntity>
        {
            Items = page,
            FilterHandled = query.Filter is not null,
            TotalCount = query.CountStrategy is null ? null : Select(query.Filter).Count(),
            CountExecution = query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
            IsEstimate = false,
            WindowApplied = windowed
        });
    }

    public Task<CountResult> Count(QueryDefinition query, ContainerName container, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Rows.CountCalls++;
        return Task.FromResult(CountResult.Exact(Select(query.Filter).LongCount()));
    }

    /// <summary>The rows matching the part of <paramref name="filter"/> this store's declaration covers.</summary>
    protected IEnumerable<TEntity> Select(Filter? filter)
    {
        var candidates = Rows.Items.ToList();
        if (filter is null) return candidates;
        var pushable = FilterSplitter.Split(filter, Rows.Support, typeof(TEntity)).Pushable;
        if (pushable is null) return candidates;
        var unbound = Unbind(pushable);
        Func<TEntity, bool> match = Rows.CaseInsensitive
            ? entity => MatchesIgnoringCase(unbound, entity)
            : InMemoryFilterEvaluator.Compile<TEntity>(unbound);
        return candidates.Where(match);
    }

    /// <summary>A counterpart bound to this store's own rows: the same identity, matching the counterpart's predicate.</summary>
    private static Filter Unbind(Filter filter) => filter switch
    {
        BoundSameIdInFilter bound => Unbind(bound.Predicate),
        AllOf all => new AllOf(all.Operands.Select(Unbind).ToArray()),
        AnyOf any => new AnyOf(any.Operands.Select(Unbind).ToArray()),
        Not not => new Not(Unbind(not.Operand)),
        _ => filter
    };

    /// <summary>The filter as a store whose collation ignores case answers it: a string comparison ignores case, the rest
    /// is the framework's own evaluation.</summary>
    private static bool MatchesIgnoringCase(Filter filter, TEntity entity) => filter switch
    {
        AllOf all => all.Operands.All(operand => MatchesIgnoringCase(operand, entity)),
        AnyOf any => any.Operands.Any(operand => MatchesIgnoringCase(operand, entity)),
        Not not => !MatchesIgnoringCase(not.Operand, entity),
        FieldFilter { Value: FilterValue.Scalar { Value: string bound } } field
            when field.Operator is FilterOperator.Eq or FilterOperator.Ne or FilterOperator.Gt or FilterOperator.Gte
                     or FilterOperator.Lt or FilterOperator.Lte &&
                 FieldPathResolver.Resolve(typeof(TEntity), field.Field).GetValue(entity) is string value =>
            (field.Operator, StringComparer.OrdinalIgnoreCase.Compare(value, bound)) switch
            {
                (FilterOperator.Eq, var order) => order == 0,
                (FilterOperator.Ne, var order) => order != 0,
                (FilterOperator.Gt, var order) => order > 0,
                (FilterOperator.Gte, var order) => order >= 0,
                (FilterOperator.Lt, var order) => order < 0,
                (_, var order) => order <= 0
            },
        _ => InMemoryFilterEvaluator.Compile<TEntity>(filter)(entity)
    };

    /// <summary>The store's own order: strings in its collation, nulls where it places them.</summary>
    private IReadOnlyList<TEntity> SortInCollation(List<TEntity> items, IReadOnlyList<SortSpec> sort)
    {
        var sorted = items.ToList();
        var nullsHigh = Rows.Nulls == NullPlacement.High;
        var strings = Rows.CaseInsensitive ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        sorted.Sort((left, right) =>
        {
            foreach (var spec in sort)
            {
                var order = CompareInCollation(ValueOf(spec.Path, left), ValueOf(spec.Path, right), strings, nullsHigh);
                if (order != 0) return spec.Desc ? -order : order;
            }
            return 0;
        });
        return sorted;
    }

    private static object? ValueOf(MemberPath path, object? value)
    {
        foreach (var member in path.Members)
        {
            if (value is null) return null;
            value = member switch
            {
                PropertyInfo property => property.GetValue(value),
                FieldInfo field => field.GetValue(value),
                _ => throw new NotSupportedException(member.GetType().Name)
            };
        }
        return value;
    }

    private static int CompareInCollation(object? left, object? right, StringComparer strings, bool nullsHigh) => (left, right) switch
    {
        (null, null) => 0,
        (null, _) => nullsHigh ? 1 : -1,
        (_, null) => nullsHigh ? -1 : 1,
        (string a, string b) => strings.Compare(a, b),
        _ => Comparer.Default.Compare(left, right)
    };

    public Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
        => Task.FromResult(Rows.Items.FirstOrDefault(item => Equals(item.Id, key.Identity)) is { } found
            ? new StoredRecord<TEntity>(WindowRows<TEntity>.Copy(found))
            : null);

    public Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
    {
        Rows.Items.RemoveAll(item => Equals(item.Id, key.Identity));
        Rows.Items.Add(WindowRows<TEntity>.Copy(record.Entity));
        return Task.CompletedTask;
    }

    public Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
        => Task.FromResult(Rows.Items.RemoveAll(item => Equals(item.Id, key.Identity)) > 0);

    public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
        ScanRequest request,
        ContainerName container,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await Task.CompletedTask;
        foreach (var item in Rows.Items.ToList())
        {
            ct.ThrowIfCancellationRequested();
            yield return new StoredRecord<TEntity>(WindowRows<TEntity>.Copy(item));
        }
    }

    public Task<long?> Clear(ContainerName container, CancellationToken ct)
    {
        var removed = Rows.Items.Count;
        Rows.Items.Clear();
        return Task.FromResult<long?>(removed);
    }
}

/// <summary>The same store with a native full-text index whose ranking is the order the rows were given in.</summary>
internal sealed class LexicalWindowStore<TEntity, TKey>(WindowRows<TEntity> rows)
    : WindowStore<TEntity, TKey>(rows), ILexicalStore<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    public Task<IReadOnlyList<LexicalMatch<TKey>>> Search(LexicalQuery query, Filter? scope, ContainerName container, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var ranked = Select(scope).Skip(query.Offset).Take(query.Size).ToList();
        return Task.FromResult<IReadOnlyList<LexicalMatch<TKey>>>(ranked
            .Select((entity, index) => new LexicalMatch<TKey>(entity.Id, ranked.Count - index, null))
            .ToList());
    }

    public Task<long> Rebuild(ContainerName container, CancellationToken ct = default)
        => Task.FromResult((long)Rows.Items.Count);

    public Task<LexicalIndexStatus> Status(ContainerName container, CancellationToken ct = default)
        => Task.FromResult(new LexicalIndexStatus(ReadWindowStoreFactory.ProviderId, [], "simple", true,
            Rows.Items.Count, Rows.Items.Count, true));
}
