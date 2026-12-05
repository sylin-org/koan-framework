using AwesomeAssertions;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Decorators;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Stores;
using Koan.Data.Core.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>
/// Cross-adapter race ORACLE for scoped deletes (DATA-0156; ledger NK-168, NK-181, NK-182, NK-303). A row leaves the
/// caller's scope between the facade's check and the store's act: scope A's row is deleted and scope B saves a row with
/// the same id. A decorator inside the facade injects that interleaving at whichever comes first, the facade's
/// visibility read returning or the delete reaching the store, so the oracle measures both the check-then-delete path
/// and the store-scoped one. A delete that carries the scope into the store removes nothing and B's row survives.
/// </summary>
public static class ScopedDeleteRace
{
    private const string Dimension = "race";
    private static readonly AsyncLocal<string?> _scope = new();
    private sealed class RaceSlot { public Interleaving? Current; }
    // One armed interleaving per async spec execution; holding a reference box lets Seed() mutate caller state.
    private static readonly AsyncLocal<RaceSlot?> _slot = new();

    public sealed class RaceDoc : Entity { public string Title { get; set; } = ""; }

    /// <summary>Declares the Logical scope dimension while the owning host composes; <see cref="Configure"/> adds the interleaving decorator.</summary>
    public static void Declare() => ConformanceScope.Logical(Dimension, static () => _scope.Value, static type => type == typeof(RaceDoc));

    public static void Configure(IServiceCollection services)
        => services.AddSingleton<IStorePathDecorator, InterleavingDecorator>();

    /// <summary>Single, many and batch deletes under scope A each lose their row to scope B mid-flight; none deletes it.</summary>
    public static async Task AssertAtomic()
    {
        _slot.Value = new RaceSlot();
        try
        {
            using var _part = EntityContext.Partition("race-" + Guid.CreateVersion7().ToString("n"));
            using var _legs = new AwesomeAssertions.Execution.AssertionScope();   // report every leg that fails

            var single = await Seed("single");
            using (Scope("A")) (await RaceDoc.Remove(single)).Should().BeFalse("the row left scope A before the store acted");
            await AssertOwnedByB(single);

            var many = await Seed("many");
            using (Scope("A")) (await RaceDoc.Remove(new[] { many })).Should().Be(0, "the row left scope A before the store acted");
            await AssertOwnedByB(many);

            var batched = await Seed("batch");
            using (Scope("A"))
            {
                var result = await RaceDoc.Batch().Delete(batched).Save();
                result.Deleted.Should().Be(0, "the row left scope A before the store acted");
                if (result.HasCompleteItemOutcomes)
                    result.Items.Select(item => item.Outcome).Should().Equal(BatchItemOutcome.Missing);
            }
            await AssertOwnedByB(batched);
        }
        finally
        {
            _scope.Value = null;
            _slot.Value = null;
        }
    }

    /// <summary>A guarded delete under a scope carries the scope too: it cannot remove another scope's row and is no
    /// longer refused for the scope's sake.</summary>
    public static async Task AssertConditionalDeleteCarriesScope()
    {
        try
        {
            using var _part = EntityContext.Partition("race-if-" + Guid.CreateVersion7().ToString("n"));
            RaceDoc mine, theirs;
            using (Scope("A")) mine = await new RaceDoc { Title = "same" }.Save();
            using (Scope("B")) theirs = await new RaceDoc { Title = "same" }.Save();

            using (Scope("A"))
            {
                (await Data<RaceDoc, string>.DeleteIf(theirs.Id, row => row.Title == "same")).Should().BeFalse();
                (await Data<RaceDoc, string>.DeleteIf(mine.Id, row => row.Title == "same")).Should().BeTrue();
            }
            using (Scope("B")) (await RaceDoc.Get(theirs.Id)).Should().NotBeNull("scope A's guarded delete must not remove it");
        }
        finally
        {
            _scope.Value = null;
        }
    }

    /// <summary>The axis report says whether this adapter carries the scope into its deletes or checks first.</summary>
    public static void AssertDeclared(IServiceProvider services, bool atStore)
    {
        var adapter = Koan.Data.Core.Axes.DataAxis.Explain<RaceDoc>(services).Adapter;
        adapter.Should().NotBeNull();
        adapter!.ScopedDeletesAtStore.Should().Be(atStore);
    }

    /// <summary>Saves A's row and arms the interleaving that moves its id to B.</summary>
    private static async Task<string> Seed(string title)
    {
        RaceDoc row;
        using (Scope("A")) row = await new RaceDoc { Title = title }.Save();
        _slot.Value!.Current = new Interleaving(row.Id);
        return row.Id;
    }

    private static async Task AssertOwnedByB(string id)
    {
        _slot.Value!.Current!.Fired.Should().BeTrue("the oracle must have interleaved the competing write");
        _slot.Value.Current = null;
        RaceDoc? survivor;
        using (Scope("B")) survivor = await RaceDoc.Get(id);
        (survivor?.Title).Should().Be("owned-by-b", "scope A's delete must not remove scope B's row");
    }

    private static IDisposable Scope(string id)
    {
        var prev = _scope.Value;
        _scope.Value = id;
        return new Pop(() => _scope.Value = prev);
    }

    private sealed class Pop(Action undo) : IDisposable { public void Dispose() => undo(); }

    private sealed class Interleaving(string id)
    {
        public bool Fired { get; private set; }

        /// <summary>Once: A's row goes, and B saves the same id, written straight to the adapter under B's stamp.</summary>
        public async Task Fire(IStorePath<RaceDoc, string> adapter, DataOperationContext operation, CancellationToken ct)
        {
            if (Fired) return;
            Fired = true;
            await adapter.Delete(operation, StoreCall.None, id, ct);
            var values = new Dictionary<string, object?>(StringComparer.Ordinal) { [ConformanceScope.StorageName(Dimension)] = "B" };
            await adapter.Upsert(operation, new StoreCall(values, null), new RaceDoc { Id = id, Title = "owned-by-b" }, ct);
        }
    }

    private static Task Interleave(IStorePath<RaceDoc, string> path, DataOperationContext operation, CancellationToken ct)
        => _slot.Value?.Current is { } race ? race.Fire(path, operation, ct) : Task.CompletedTask;

    private sealed class InterleavingDecorator : IStorePathDecorator
    {
        public IStorePath<TEntity, TKey>? TryDecorate<TEntity, TKey>(
            IStorePath<TEntity, TKey> path, DataRepositoryDecorationContext context, IServiceProvider services)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => typeof(TEntity) == typeof(RaceDoc) && typeof(TKey) == typeof(string)
                ? (IStorePath<TEntity, TKey>)(object)new InterleavingPath((IStorePath<RaceDoc, string>)(object)path)
                : null;
    }

    private sealed class InterleavingPath(IStorePath<RaceDoc, string> inner) : DelegatingStorePath<RaceDoc, string>(inner)
    {
        // The check: the facade's visibility read returns, and the row then leaves scope.
        public override async Task<RepositoryQueryResult<RaceDoc>> Query(
            DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        {
            var result = await Inner.Query(operation, query, ct);
            await Interleave(Inner, operation, ct);
            return result;
        }

        public override async Task<bool> Delete(DataOperationContext operation, StoreCall call, string id, CancellationToken ct)
        {
            await Interleave(Inner, operation, ct);
            return await Inner.Delete(operation, call, id, ct);
        }

        public override async Task<int> DeleteMany(
            DataOperationContext operation, StoreCall call, IEnumerable<string> ids, CancellationToken ct)
        {
            var list = ids.ToList();
            await Interleave(Inner, operation, ct);
            return await Inner.DeleteMany(operation, call, list, ct);
        }

        public override async Task<bool> ConditionalDelete(
            DataOperationContext operation, StoreCall call, string id, Filter guard, CancellationToken ct)
        {
            await Interleave(Inner, operation, ct);
            return await Inner.ConditionalDelete(operation, call, id, guard, ct);
        }

        public override async Task<int> ConditionalDeleteMany(
            DataOperationContext operation, StoreCall call, IReadOnlyList<string> ids, Filter guard, CancellationToken ct)
        {
            await Interleave(Inner, operation, ct);
            return await Inner.ConditionalDeleteMany(operation, call, ids, guard, ct);
        }

        public override async Task<BatchResult> SaveBatch(
            DataOperationContext operation, StoreCall call, IBatchSet<RaceDoc, string> batch,
            BatchOptions? options, CancellationToken ct)
        {
            await Interleave(Inner, operation, ct);
            return await Inner.SaveBatch(operation, call, batch, options, ct);
        }
    }
}
