using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core.Capabilities;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Containers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

/// <summary>
/// DATA-0106 §2/§4 — the read-filter contributor seam proven predicate-generic on the real SQLite adapter
/// (RowScoped, real <c>AddKoan()</c>, ARCH-0079). The decisive <b>"would Moderation hit a wall?"</b> test: a fake
/// moderation axis rides as a <i>pure contributor</i> — the row's own <c>ModStatus</c>, plus an
/// <see cref="IReadFilterContributor"/> that scopes reads by a <b>non-equality</b> predicate (<c>ModStatus != "hidden"</c>). It must AND-fold into every read site — Query/All, Count, the get-by-id and
/// delete-by-id IDOR lowering, and the mass-delete paths (DeleteMany/DeleteAll/RemoveAll) — and fail closed when the
/// predicate is not pushable (§4b). No Moderation module exists; the fake axis is the whole proof.
/// </summary>
public sealed class ReadFilterContributorSpec(SqliteFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqliteFixture>(fixture, output), IDisposable, IClassFixture<SqliteFixture>
{
    private static readonly AsyncLocal<bool> _moderator = new();        // a moderator sees every row (no read predicate)

    public void Dispose()
    {
        _moderator.Value = false;
    }

    private static IDisposable AsModerator()
    {
        var prev = _moderator.Value;
        _moderator.Value = true;
        return new Pop(() => _moderator.Value = prev);
    }

    private sealed class Pop(Action undo) : IDisposable { public void Dispose() => undo(); }

    public sealed class Doc : Entity
    {
        public string Title { get; set; } = "";
        public string ModStatus { get; set; } = "";   // the row's own moderation status
    }

    // A NON-equality predicate (Filter has no Ne factory; build it from the operator).
    private static Filter Ne(string field, object? value)
        => Filter.On(FieldPath.Of(field), FilterOperator.Ne, FilterValue.Of(value));

    // The non-equality read-visibility contributor: everyone but a moderator is scoped to non-hidden rows.
    private sealed class ModerationReadContributor : IReadFilterContributor
    {
        public Filter? ReadFilter(Koan.Data.Core.Pipeline.ReadScopeInput input)
        {
            if (input.Entity.EntityType != typeof(Doc)) return null;
            if (_moderator.Value) return null;                          // moderator sees all
            return Ne("ModStatus", "hidden");                        // a NON-equality row-visibility predicate
        }
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
        public bool ExcludesFromCache(Type entityType) => entityType == typeof(Doc);
    }

    // A contributor whose predicate the adapter cannot push (IgnoreCase is NOT in RelationalFilterSupport) — §4b.
    private sealed class UnpushableReadContributor : IReadFilterContributor
    {
        public Filter? ReadFilter(Koan.Data.Core.Pipeline.ReadScopeInput input)
            => input.Entity.EntityType == typeof(Doc)
                ? new FieldFilter(FieldPath.Of("Title"), FilterOperator.Eq, FilterValue.Of("x"), IgnoreCase: true)
                : null;
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
        public bool ExcludesFromCache(Type entityType) => entityType == typeof(Doc);
    }

    // A PURE predicate axis — a read-filter contributor with NO managed field, scoping on a CLR property. The
    // moderation shape DATA-0106 §2 blesses. Proves the raw/CAS fail-closed rides the contributor union (not _managed).
    private sealed class TitleReadContributor : IReadFilterContributor
    {
        public Filter? ReadFilter(Koan.Data.Core.Pipeline.ReadScopeInput input)
            => input.Entity.EntityType == typeof(Doc) ? Ne("Title", "secret") : null;
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.RowScoped;
        public bool ExcludesFromCache(Type entityType) => entityType == typeof(Doc);
    }

    [Fact(DisplayName = "Sqlite: a non-equality read-filter contributor scopes Query/Count and adds no auto-equality for the moderator")]
    public async Task Non_equality_predicate_scopes_query_and_count()
    {
        RequireBackingStore();
        await using var host = await Boot(s => s.AddSingleton<IReadFilterContributor, ModerationReadContributor>());
        using var _ = Lease(NewPartition());

        Doc visible, hidden;
        visible = await new Doc { Title = "v", ModStatus = "visible" }.Save();
        hidden = await new Doc { Title = "h", ModStatus = "hidden" }.Save();

        // Query/All — a normal viewer never sees the hidden row; the predicate folds at the store.
        (await Doc.All()).Select(d => d.Id).Should().Equal(visible.Id);
        // Moderator sees BOTH — the contributor returns no predicate for a moderator, and nothing else filters ModStatus.
        using (AsModerator()) (await Doc.All()).Select(d => d.Id).Should().BeEquivalentTo(new[] { visible.Id, hidden.Id });

        // Count folds the same predicate (a distinct read site).
        (await Data<Doc, string>.Count(QueryDefinition.All)).Should().Be(1);
        using (AsModerator()) (await Data<Doc, string>.Count(QueryDefinition.All)).Should().Be(2);
    }

    [Fact(DisplayName = "Sqlite: a non-equality read-filter contributor IDOR-protects get-by-id and delete-by-id")]
    public async Task Non_equality_predicate_protects_key_operations()
    {
        RequireBackingStore();
        await using var host = await Boot(s => s.AddSingleton<IReadFilterContributor, ModerationReadContributor>());
        using var _ = Lease(NewPartition());

        Doc visible, hidden;
        visible = await new Doc { Title = "v", ModStatus = "visible" }.Save();
        hidden = await new Doc { Title = "h", ModStatus = "hidden" }.Save();

        // get-by-id IDOR — a viewer cannot fetch the hidden row by guessing its id; GetMany returns only the visible.
        (await Doc.Get(hidden.Id)).Should().BeNull();
        (await Doc.Get(visible.Id)).Should().NotBeNull();
        (await Doc.Get(new[] { visible.Id, hidden.Id })).Where(d => d is not null).Select(d => d!.Id).Should().Equal(visible.Id);
        using (AsModerator()) (await Doc.Get(hidden.Id)).Should().NotBeNull();

        // delete-by-id IDOR — a viewer cannot delete the hidden row it cannot see.
        (await Doc.Remove(hidden.Id)).Should().BeFalse();
        using (AsModerator()) (await Doc.Get(hidden.Id)).Should().NotBeNull();   // still present
    }

    [Fact(DisplayName = "Sqlite: a non-equality read-filter contributor scopes the mass-delete paths (DeleteMany/DeleteAll/RemoveAll)")]
    public async Task Non_equality_predicate_scopes_mass_deletes()
    {
        RequireBackingStore();
        await using var host = await Boot(s => s.AddSingleton<IReadFilterContributor, ModerationReadContributor>());
        using var _ = Lease(NewPartition());

        Doc visible, hidden;
        visible = await new Doc { Title = "v", ModStatus = "visible" }.Save();
        hidden = await new Doc { Title = "h", ModStatus = "hidden" }.Save();

        // DeleteMany over both ids only deletes the visible one (the hidden is not in the viewer's scope).
        (await Doc.Remove(new[] { visible.Id, hidden.Id })).Should().Be(1);
        using (AsModerator()) (await Doc.Get(hidden.Id)).Should().NotBeNull();

        // Re-add a visible row, then DeleteAll under the viewer scope wipes only the viewer-visible rows; hidden survives.
        Doc visible2;
        visible2 = await new Doc { Title = "v2", ModStatus = "visible" }.Save();
        await Data<Doc, string>.DeleteAll();
        using (AsModerator()) (await Doc.All()).Select(d => d.Id).Should().Equal(hidden.Id);

        // RemoveAll is likewise a SCOPED wipe — never an unscoped truncate across the visibility boundary.
        await new Doc { Title = "v3", ModStatus = "visible" }.Save();
        await Doc.RemoveAll();
        using (AsModerator()) (await Doc.All()).Select(d => d.Id).Should().Equal(hidden.Id);
    }

    [Fact(DisplayName = "Sqlite: a non-equality read-filter contributor scopes batch delete; the hidden id reports Missing")]
    public async Task Non_equality_predicate_scopes_batch_delete()
    {
        RequireBackingStore();
        await using var host = await Boot(s => s.AddSingleton<IReadFilterContributor, ModerationReadContributor>());
        using var _ = Lease(NewPartition());

        Doc visible, hidden;
        visible = await new Doc { Title = "v", ModStatus = "visible" }.Save();
        hidden = await new Doc { Title = "h", ModStatus = "hidden" }.Save();

        // DATA-0124: a batch delete applies the single Delete's visibility rule — the viewer cannot delete the hidden row.
        var result = await Doc.Batch().Delete(hidden.Id).Delete(visible.Id).Save();

        result.Deleted.Should().Be(1);
        result.HasCompleteItemOutcomes.Should().BeTrue();
        result.Items.Select(item => (item.Index, item.Operation, item.Outcome)).Should().Equal(
            (0, BatchOperation.Delete, BatchItemOutcome.Missing),
            (1, BatchOperation.Delete, BatchItemOutcome.Applied));
        using (AsModerator()) (await Doc.All()).Select(d => d.Id).Should().Equal(hidden.Id);
    }

    [Fact(DisplayName = "Sqlite: a remove-Lifecycle batch with invisible and missing ids deletes only the visible row and completes its handlers")]
    public async Task Lifecycle_batch_with_invisible_and_missing_ids_completes()
    {
        RequireBackingStore();
        var before = new List<string>();
        var after = new List<string>();
        await using var host = await Boot(
            () =>
            {
                Doc.Lifecycle
                    .BeforeRemove(context => { before.Add(context.Current.Id); return context.Proceed(); })
                    .AfterRemove(context => after.Add(context.Current.Id));
            },
            s => s.AddSingleton<IReadFilterContributor, ModerationReadContributor>());
        using var _ = Lease(NewPartition());

        Doc visible, hidden;
        visible = await new Doc { Title = "v", ModStatus = "visible" }.Save();
        hidden = await new Doc { Title = "h", ModStatus = "hidden" }.Save();

        // Every queued id invisible: nothing is dispatched, no handler runs, the hidden row survives (NK-003/NK-005).
        var none = await Doc.Batch().Delete(hidden.Id).Save();
        none.Deleted.Should().Be(0);
        none.Items.Select(item => item.Outcome).Should().Equal(BatchItemOutcome.Missing);
        before.Should().BeEmpty();
        after.Should().BeEmpty();

        // A mix of hidden, missing and visible ids: the outcomes stay aligned with the builder order and the visible
        // row's AfterRemove runs after the commit (NK-017).
        var mixed = await Doc.Batch().Delete(hidden.Id).Delete("missing-" + Guid.CreateVersion7().ToString("n")).Delete(visible.Id).Save();
        mixed.Deleted.Should().Be(1);
        mixed.Items.Select(item => item.Outcome).Should().Equal(
            BatchItemOutcome.Missing, BatchItemOutcome.Missing, BatchItemOutcome.Applied);
        before.Should().Equal(visible.Id);
        after.Should().Equal(visible.Id);
        using (AsModerator()) (await Doc.All()).Select(d => d.Id).Should().Equal(hidden.Id);
    }

    [Fact(DisplayName = "Sqlite: a read-filter contributor whose predicate the adapter cannot push fails closed (no in-memory residual leak)")]
    public async Task Unpushable_read_predicate_fails_closed()
    {
        RequireBackingStore();
        await using var host = await Boot(s => s.AddSingleton<IReadFilterContributor, UnpushableReadContributor>());
        using var _ = Lease(NewPartition());

        // IgnoreCase is not in RelationalFilterSupport → the isolation predicate would residual-filter in memory (a leak).
        // §4b: the read fails closed instead.
        var act = async () => await Doc.All();
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("*cannot fully*");
    }

    [Fact(DisplayName = "Sqlite: a PURE predicate read-filter axis (no managed field) fails closed on raw query")]
    public async Task Pure_predicate_axis_fails_closed_on_raw_query()
    {
        RequireBackingStore();
        // The pure-predicate (moderation) shape with NO managed field. The old guard gated on _managed.Count>0 and would have let the opaque raw SQL slip through UNISOLATED (adversarial-review
        // HIGH #1). The fail-closed trigger now rides the contributor union via IsReadScoped().
        await using var host = await Boot(s => s.AddSingleton<IReadFilterContributor, TitleReadContributor>());
        using var _ = Lease(NewPartition());

        var act = async () => await Doc.QueryRaw("SELECT Id, Json FROM Doc");
        await act.Should().ThrowAsync<NotSupportedException>();
    }

    [Fact(DisplayName = "Sqlite: opaque SQL instructions fail closed under a read scope, as raw queries do (NK-046)")]
    public async Task Opaque_instructions_fail_closed_under_a_read_scope()
    {
        RequireBackingStore();
        await using var host = await Boot(s => s.AddSingleton<IReadFilterContributor, TitleReadContributor>());
        using var _ = Lease(NewPartition());
        await new Doc { Title = "a" }.Save();

        var read = async () => await Data<Doc, string>.Execute<long>(
            Koan.Data.Abstractions.Instructions.InstructionSql.Scalar("SELECT 1", Koan.Data.Abstractions.Sources.DataOperationEffect.Read));
        await read.Should().ThrowAsync<NotSupportedException>("the SQL is opaque and cannot carry the read predicate");
        var write = async () => await Data<Doc, string>.Execute("SELECT 1", Koan.Data.Abstractions.Sources.DataOperationEffect.Write);
        await write.Should().ThrowAsync<NotSupportedException>();

        // Schema instructions carry no rows and stay available.
        (await Data<Doc, string>.Execute<bool>(new Koan.Data.Abstractions.Instructions.Instruction(
            Koan.Data.Abstractions.Instructions.DataInstructions.EnsureCreated))).Should().BeTrue();
    }

    [Fact(DisplayName = "Sqlite: the Clear instruction fails closed under a read scope instead of wiping hidden rows (NK-046, NK-101)")]
    public async Task Clear_instruction_fails_closed_under_a_read_scope()
    {
        RequireBackingStore();
        await using var host = await Boot(s => s.AddSingleton<IReadFilterContributor, ModerationReadContributor>());
        using var _ = Lease(NewPartition());

        await new Doc { Title = "v", ModStatus = "visible" }.Save();
        await new Doc { Title = "h", ModStatus = "hidden" }.Save();

        var clear = async () => await Data<Doc, string>.Execute<int>(new Koan.Data.Abstractions.Instructions.Instruction(
            Koan.Data.Abstractions.Instructions.DataInstructions.Clear));
        await clear.Should().ThrowAsync<NotSupportedException>();

        using (AsModerator()) (await Doc.All()).Should().HaveCount(2, "nothing was deleted");
    }

    private static readonly AsyncLocal<string?> _region = new();

    [Fact(DisplayName = "Sqlite: a Direct session refuses while a scope dimension value is bound (NK-046, NK-066)")]
    public async Task Direct_session_refuses_under_a_bound_scope_dimension()
    {
        RequireBackingStore();
        await using var host = await Boot(() => ConformanceScope.Logical("region", () => _region.Value, t => t == typeof(Doc)));
        using var _ = Lease(NewPartition());
        var direct = () => host.Services.GetRequiredService<IDataService>().Direct(adapter: "sqlite")
            .Effect(Koan.Data.Abstractions.Sources.DataOperationEffect.Read).Scalar<long>("SELECT 1");

        _region.Value = "north";
        try
        {
            await direct.Should().ThrowAsync<NotSupportedException>("opaque provider commands cannot carry the scope predicate");
        }
        finally
        {
            _region.Value = null;
        }

        (await direct()).Should().Be(1, "with no scope value bound the session runs");
    }
}
