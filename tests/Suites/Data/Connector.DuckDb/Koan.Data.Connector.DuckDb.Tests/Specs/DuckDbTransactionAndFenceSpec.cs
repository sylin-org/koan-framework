using Koan.Data.Core.Naming;
using DuckDB.NET.Data;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

public sealed class DuckDbTransactionAndFenceSpec(DuckDbFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<DuckDbFixture>(fixture, output)
{
    [Fact(DisplayName = "DuckDb: atomic commit commits across entity types and rolls back on failure")]
    public async Task Atomic_commit_commits_together_and_rolls_back_on_throw()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("duck-atomic"));

        Data<Order, string>.Capabilities.Has(DataCaps.Write.AtomicCommit).Should().BeTrue();
        Data<Order, string>.Capabilities.Has(DataCaps.Write.HeldTransaction).Should().BeTrue();
        Data<Order, string>.Capabilities.Has(DataCaps.Write.ConditionalDelete).Should().BeTrue();

        var order = new Order { Title = "ship" };
        var line = new Line { Sku = "sku-1" };
        using (EntityContext.Transaction("atomic-ok", TransactionGuarantee.Atomic))
        {
            await order.Save();
            await line.Save();
            await EntityContext.Commit();
        }
        (await Order.Get(order.Id))!.Title.Should().Be("ship");
        (await Line.Get(line.Id))!.Sku.Should().Be("sku-1");

        var rolledBackOrder = new Order { Title = "never" };
        var work = async () =>
        {
            using (EntityContext.Transaction("atomic-fail", TransactionGuarantee.Atomic))
            {
                await rolledBackOrder.Save();
                throw new InvalidOperationException("abort");
            }
        };
        await work.Should().ThrowAsync<InvalidOperationException>().WithMessage("abort");
        (await Order.Get(rolledBackOrder.Id)).Should().BeNull();
    }

    [Fact(DisplayName = "DuckDb: held transaction rolls back DDL and invalidates readiness on rollback")]
    public async Task Held_transaction_rolls_back_ddl_and_invalidates_readiness()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("duck-hold-ddl-rollback"));

        var first = new Order { Title = "rolled-back-ddl" };
        using (await EntityContext.Hold("hold-ddl"))
        {
            // Table is provisioned inside the held RelationalUnit; rollback drops the table and
            // must invalidate readiness so the subsequent save re-creates it.
            await first.Save();
            (await Order.Get(first.Id))!.Title.Should().Be("rolled-back-ddl");
            await EntityContext.Rollback();
        }

        (await Order.Get(first.Id)).Should().BeNull();
        var after = await new Order { Title = "after-rollback" }.Save();
        (await Order.Get(after.Id))!.Title.Should().Be("after-rollback");
    }

    [Fact(DisplayName = "DuckDb: conditional delete removes only rows matching guard")]
    public async Task Conditional_delete_and_bulk_conditional_delete_respect_guard()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("duck-cond-delete"));

        var a = await new Order { Title = "keep" }.Save();
        var b = await new Order { Title = "drop" }.Save();
        var c = await new Order { Title = "drop" }.Save();

        var repo = (IConditionalDeleteRepository<Order, string>)host.Services
            .GetRequiredService<IDataService>()
            .GetRepository<Order, string>();

        (await repo.ConditionalDelete(a.Id, Filter.Eq(nameof(Order.Title), "drop"))).Should().BeFalse();
        (await Order.Get(a.Id)).Should().NotBeNull();

        (await repo.ConditionalDeleteMany([a.Id, b.Id, c.Id], Filter.Eq(nameof(Order.Title), "drop"))).Should().Be(2);
        (await Order.Get(a.Id)).Should().NotBeNull();
        (await Order.Get(b.Id)).Should().BeNull();
        (await Order.Get(c.Id)).Should().BeNull();
    }

    [Fact(DisplayName = "DuckDb: WEB-0074 read-only fence enforces read-only outside hold and batch fence inside hold")]
    public async Task Read_only_fence_enforces_outside_and_inside_hold()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("duck-web0074"));

        await new FenceProbe { Label = "kept" }.Save();
        var tableName = StorageNameGenerator.Compose(
            typeof(FenceProbe),
            EntityContext.Current?.Partition,
            host.Services.GetRequiredService<DuckDbAdapterFactory>().GetNamingCapability(host.Services)).Value;
        var quotedTable = $"\"{tableName}\"";
        var repo = (IRawQueryRepository<FenceProbe, string>)host.Services
            .GetRequiredService<IDataService>()
            .GetRepository<FenceProbe, string>();

        // Multi-statement raw read refused outside hold
        await FluentActions.Invoking(() => Data<FenceProbe, string>.QueryRaw($"1 = 1; DELETE FROM {quotedTable}"))
            .Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*exactly one statement*");
        await FluentActions.Invoking(() => repo.CountRaw($"1 = 1; DELETE FROM {quotedTable}", null))
            .Should().ThrowAsync<NotSupportedException>()
            .WithMessage("*exactly one statement*");

        // Outside hold: Read-labelled SQL instruction runs inside BEGIN TRANSACTION READ ONLY and engine rejects write
        await FluentActions.Invoking(() => Data<FenceProbe, string>.Execute<int>(
                InstructionSql.NonQuery($"DELETE FROM {quotedTable}", DataOperationEffect.Read)))
            .Should().ThrowAsync<DuckDBException>()
            .WithMessage("*read-only*");

        (await Data<FenceProbe, string>.Count()).Should().Be(1);

        // Inside hold: QueryRaw sees uncommitted write while mutating Read-labelled instruction is fenced by RawSql.RequireReadOnlyBatchFence
        using (await EntityContext.Hold("duck-fence-hold"))
        {
            await new FenceProbe { Label = "inside-hold" }.Save();
            (await Data<FenceProbe, string>.QueryRaw("1 = 1")).Should().HaveCount(2);

            await FluentActions.Invoking(() => Data<FenceProbe, string>.Execute<int>(
                    InstructionSql.NonQuery($"DELETE FROM {quotedTable}", DataOperationEffect.Read)))
                .Should().ThrowAsync<NotSupportedException>();

            await EntityContext.Commit();
        }

        (await Data<FenceProbe, string>.Count()).Should().Be(2);
    }

    [Storage(Name = "KOAN_DUCKDB_TX_ORDER")]
    private sealed class Order : Entity
    {
        public string Title { get; set; } = "";
    }

    [Storage(Name = "KOAN_DUCKDB_TX_LINE")]
    private sealed class Line : Entity
    {
        public string Sku { get; set; } = "";
    }

    [Storage(Name = "KOAN_DUCKDB_FENCE_PROBE")]
    private sealed class FenceProbe : Entity
    {
        public string Label { get; set; } = "";
    }
}
