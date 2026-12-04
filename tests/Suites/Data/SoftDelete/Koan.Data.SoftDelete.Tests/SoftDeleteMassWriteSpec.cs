using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Core;
using Koan.Data.Core.Decorators;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Stores;
using Koan.Data.Core.Model;
using Koan.Data.SoftDelete;
using Koan.Testing.Containers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.SoftDelete.Tests;

/// <summary>
/// NK-289: a mass soft delete is one native bulk write, not a loop of single upserts. A store that refuses the write
/// part-way through must not leave some rows soft-deleted and others not. A decorator inside the facade counts the
/// native writes and fails the third row a single upsert would carry, or the whole bulk write that carries it.
/// </summary>
public sealed class SoftDeleteMassWriteSpec(SqliteFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqliteFixture>(fixture, output)
{
    [SoftDelete]
    public sealed class Ledger : Entity { public string Title { get; set; } = ""; }

    private const int FailAt = 3;
    private static volatile Writes? _writes;

    private sealed class Writes
    {
        public int Singles;
        public int Bulks;
        public bool Armed;
    }

    [Fact(DisplayName = "A mass soft delete is one bulk write: a refused write leaves no row half-deleted (NK-289)")]
    public async Task Mass_soft_delete_is_one_bulk_write()
    {
        RequireBackingStore();
        await using var host = await Boot(services =>
            services.AddSingleton<IStorePathDecorator, CountingDecorator>());
        using var _ = Lease(NewPartition());
        try
        {
            _writes = new Writes();
            var ids = new List<string>();
            for (var index = 0; index < 5; index++) ids.Add((await new Ledger { Title = $"row-{index}" }.Save()).Id);

            _writes = new Writes { Armed = true };
            var act = () => Ledger.Remove(ids);
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*refused*");
            (await Ledger.All()).Should().HaveCount(5, "a refused mass soft delete must not hide part of the set");

            _writes = new Writes();
            (await Ledger.Remove(ids)).Should().Be(5);
            _writes.Bulks.Should().Be(1, "the whole set is one native bulk write");
            _writes.Singles.Should().Be(0);
            (await Ledger.All()).Should().BeEmpty();
            using (Ledger.WithDeleted()) (await Ledger.All()).Should().HaveCount(5);
        }
        finally
        {
            _writes = null;
        }
    }

    private sealed class CountingDecorator : IStorePathDecorator
    {
        public IStorePath<TEntity, TKey>? TryDecorate<TEntity, TKey>(
            IStorePath<TEntity, TKey> path, DataRepositoryDecorationContext context, IServiceProvider services)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => typeof(TEntity) == typeof(Ledger) && typeof(TKey) == typeof(string)
                ? new CountingPath<TEntity, TKey>(path)
                : null;
    }

    private sealed class CountingPath<TEntity, TKey>(IStorePath<TEntity, TKey> inner)
        : DelegatingStorePath<TEntity, TKey>(inner)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        public override Task<TEntity> Upsert(DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        {
            if (_writes is { } writes && ++writes.Singles == FailAt && writes.Armed)
                throw new InvalidOperationException("The store refused the write.");
            return Inner.Upsert(operation, call, model, ct);
        }

        public override Task<int> UpsertMany(
            DataOperationContext operation, StoreCall call, IEnumerable<TEntity> models, CancellationToken ct)
        {
            var list = models.ToList();
            if (_writes is { } writes && ++writes.Bulks > 0 && writes.Armed && list.Count >= FailAt)
                throw new InvalidOperationException("The store refused the write.");
            return Inner.UpsertMany(operation, call, list, ct);
        }
    }
}
