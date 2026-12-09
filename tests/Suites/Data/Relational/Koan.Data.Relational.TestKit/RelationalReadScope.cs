using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Relational.TestKit;

/// <summary>
/// The relational read-scope oracle (DATA-0106 §2/§4, NK-046): a fake moderation axis rides as a pure
/// <see cref="IReadFilterContributor"/> (a NON-equality predicate over the row's own <c>ModStatus</c>) and must fold into
/// every read site, and every opaque path must fail closed under a read scope. One body for every relational adapter; an
/// adapter keeps nothing of it. The entity and contributors live outside the generic conformance class so one closed type
/// serves every adapter's host.
/// </summary>
public static class RelationalReadScope
{
    private static readonly AsyncLocal<bool> _moderator = new();
    private static readonly AsyncLocal<string?> _region = new();

    public sealed class ScopedDoc : Entity
    {
        public string Title { get; set; } = "";
        public string ModStatus { get; set; } = "";
    }

    private static Filter Ne(string field, object? value)
        => Filter.On(FieldPath.Of(field), FilterOperator.Ne, FilterValue.Of(value));

    /// <summary>Everyone but a moderator is scoped to non-hidden rows.</summary>
    public sealed class ModerationContributor : IReadFilterContributor
    {
        public Filter? ReadFilter(ReadScopeInput input)
            => input.Entity.EntityType != typeof(ScopedDoc) || _moderator.Value ? null : Ne("ModStatus", "hidden");
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
        public bool ExcludesFromCache(Type entityType) => entityType == typeof(ScopedDoc);
    }

    /// <summary>A predicate no relational adapter can push (IgnoreCase is not in the relational filter support): §4b.</summary>
    public sealed class UnpushableContributor : IReadFilterContributor
    {
        public Filter? ReadFilter(ReadScopeInput input)
            => input.Entity.EntityType == typeof(ScopedDoc)
                ? new FieldFilter(FieldPath.Of("Title"), FilterOperator.Eq, FilterValue.Of("x"), IgnoreCase: true)
                : null;
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
        public bool ExcludesFromCache(Type entityType) => entityType == typeof(ScopedDoc);
    }

    /// <summary>A pure predicate axis (no managed field) scoping on a CLR property.</summary>
    public sealed class TitleContributor : IReadFilterContributor
    {
        public Filter? ReadFilter(ReadScopeInput input)
            => input.Entity.EntityType == typeof(ScopedDoc) ? Ne("Title", "secret") : null;
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
        public bool ExcludesFromCache(Type entityType) => entityType == typeof(ScopedDoc);
    }

    public static IDisposable AsModerator()
    {
        var previous = _moderator.Value;
        _moderator.Value = true;
        return new Restore(() => _moderator.Value = previous);
    }

    /// <summary>Declares a Logical scope dimension named <c>region</c> while the owning host composes.</summary>
    public static void DeclareRegion()
        => ConformanceScope.Logical("region", static () => _region.Value, static type => type == typeof(ScopedDoc));

    public static IDisposable InRegion(string region)
    {
        var previous = _region.Value;
        _region.Value = region;
        return new Restore(() => _region.Value = previous);
    }

    private sealed class Restore(Action undo) : IDisposable { public void Dispose() => undo(); }

    private static async Task<(ScopedDoc Visible, ScopedDoc Hidden)> SeedPair()
        => (await new ScopedDoc { Title = "v", ModStatus = "visible" }.Save(),
            await new ScopedDoc { Title = "h", ModStatus = "hidden" }.Save());

    public static async Task AssertQueryAndCountAreScoped()
    {
        var (visible, hidden) = await SeedPair();

        (await ScopedDoc.All()).Select(d => d.Id).Should().Equal(visible.Id);
        using (AsModerator())
            (await ScopedDoc.All()).Select(d => d.Id).Should().BeEquivalentTo(new[] { visible.Id, hidden.Id });

        (await Data<ScopedDoc, string>.Count(QueryDefinition.All)).Should().Be(1);
        using (AsModerator())
            (await Data<ScopedDoc, string>.Count(QueryDefinition.All)).Should().Be(2);
    }

    public static async Task AssertKeyOperationsAreProtected()
    {
        var (visible, hidden) = await SeedPair();

        (await ScopedDoc.Get(hidden.Id)).Should().BeNull();
        (await ScopedDoc.Get(visible.Id)).Should().NotBeNull();
        (await ScopedDoc.Get(new[] { visible.Id, hidden.Id })).Where(d => d is not null).Select(d => d!.Id)
            .Should().Equal(visible.Id);
        using (AsModerator()) (await ScopedDoc.Get(hidden.Id)).Should().NotBeNull();

        (await ScopedDoc.Remove(hidden.Id)).Should().BeFalse();
        using (AsModerator()) (await ScopedDoc.Get(hidden.Id)).Should().NotBeNull();
    }

    public static async Task AssertMassDeletesAreScoped()
    {
        var (visible, hidden) = await SeedPair();

        (await ScopedDoc.Remove(new[] { visible.Id, hidden.Id })).Should().Be(1);
        using (AsModerator()) (await ScopedDoc.Get(hidden.Id)).Should().NotBeNull();

        await new ScopedDoc { Title = "v2", ModStatus = "visible" }.Save();
        await Data<ScopedDoc, string>.DeleteAll();
        using (AsModerator()) (await ScopedDoc.All()).Select(d => d.Id).Should().Equal(hidden.Id);

        // RemoveAll is likewise a SCOPED wipe, never an unscoped truncate across the visibility boundary.
        await new ScopedDoc { Title = "v3", ModStatus = "visible" }.Save();
        await ScopedDoc.RemoveAll();
        using (AsModerator()) (await ScopedDoc.All()).Select(d => d.Id).Should().Equal(hidden.Id);
    }

    public static async Task AssertBatchDeleteIsScoped()
    {
        var (visible, hidden) = await SeedPair();

        // DATA-0124: a batch delete applies the single Delete's visibility rule; the viewer cannot delete the hidden row.
        var result = await ScopedDoc.Batch().Delete(hidden.Id).Delete(visible.Id).Save();

        result.Deleted.Should().Be(1);
        result.HasCompleteItemOutcomes.Should().BeTrue();
        result.Items.Select(item => (item.Index, item.Operation, item.Outcome)).Should().Equal(
            (0, BatchOperation.Delete, BatchItemOutcome.Missing),
            (1, BatchOperation.Delete, BatchItemOutcome.Applied));
        using (AsModerator()) (await ScopedDoc.All()).Select(d => d.Id).Should().Equal(hidden.Id);
    }

    public static void DeclareLifecycle(List<string> before, List<string> after)
        => ScopedDoc.Lifecycle
            .BeforeRemove(context => { before.Add(context.Current.Id); return context.Proceed(); })
            .AfterRemove(context => after.Add(context.Current.Id));

    public static async Task AssertLifecycleBatchCompletes(List<string> before, List<string> after)
    {
        var (visible, hidden) = await SeedPair();

        // Every queued id invisible: nothing is dispatched, no handler runs, the hidden row survives.
        var none = await ScopedDoc.Batch().Delete(hidden.Id).Save();
        none.Deleted.Should().Be(0);
        none.Items.Select(item => item.Outcome).Should().Equal(BatchItemOutcome.Missing);
        before.Should().BeEmpty();
        after.Should().BeEmpty();

        // A mix of hidden, missing and visible ids: outcomes stay aligned with the builder order and the visible row's
        // AfterRemove runs after the commit.
        var mixed = await ScopedDoc.Batch().Delete(hidden.Id)
            .Delete("missing-" + Guid.CreateVersion7().ToString("n")).Delete(visible.Id).Save();
        mixed.Deleted.Should().Be(1);
        mixed.Items.Select(item => item.Outcome).Should().Equal(
            BatchItemOutcome.Missing, BatchItemOutcome.Missing, BatchItemOutcome.Applied);
        before.Should().Equal(visible.Id);
        after.Should().Equal(visible.Id);
        using (AsModerator()) (await ScopedDoc.All()).Select(d => d.Id).Should().Equal(hidden.Id);
    }

    public static async Task AssertUnpushablePredicateFailsClosed()
    {
        var act = async () => await ScopedDoc.All();
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*cannot fully*");
    }

    public static async Task AssertRawQueryFailsClosed()
    {
        var act = async () => await ScopedDoc.QueryRaw("1 = 1");
        await act.Should().ThrowAsync<NotSupportedException>();
    }

    public static async Task AssertOpaqueInstructionsFailClosed()
    {
        await new ScopedDoc { Title = "a" }.Save();

        var read = async () => await Data<ScopedDoc, string>.Execute<long>(
            Koan.Data.Abstractions.Instructions.InstructionSql.Scalar("SELECT 1", Koan.Data.Abstractions.Sources.DataOperationEffect.Read));
        await read.Should().ThrowAsync<NotSupportedException>("the SQL is opaque and cannot carry the read predicate");
        var write = async () => await Data<ScopedDoc, string>.Execute("SELECT 1", Koan.Data.Abstractions.Sources.DataOperationEffect.Write);
        await write.Should().ThrowAsync<NotSupportedException>();

        // Schema instructions carry no rows and stay available.
        (await Data<ScopedDoc, string>.Execute<bool>(new Koan.Data.Abstractions.Instructions.Instruction(
            Koan.Data.Abstractions.Instructions.DataInstructions.EnsureCreated))).Should().BeTrue();
    }

    public static async Task AssertClearFailsClosed()
    {
        await SeedPair();

        var clear = async () => await Data<ScopedDoc, string>.Execute<int>(new Koan.Data.Abstractions.Instructions.Instruction(
            Koan.Data.Abstractions.Instructions.DataInstructions.Clear));
        await clear.Should().ThrowAsync<NotSupportedException>();

        using (AsModerator()) (await ScopedDoc.All()).Should().HaveCount(2, "nothing was deleted");
    }

    /// <summary>A Direct session refuses while a scope dimension value is bound and runs when none is (NK-046, NK-066).</summary>
    public static async Task AssertDirectSessionRefusesUnderABoundScope(IServiceProvider services, string scalarOne)
    {
        var direct = () => services.GetRequiredService<IDataService>().Direct(source: "Default")
            .Effect(Koan.Data.Abstractions.Sources.DataOperationEffect.Read).Scalar<long>(scalarOne);

        using (InRegion("north"))
            await direct.Should().ThrowAsync<NotSupportedException>("opaque provider commands cannot carry the scope predicate");

        (await direct()).Should().Be(1, "with no scope value bound the session runs");
    }
}
