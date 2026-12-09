using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.Relational.TestKit;

/// <summary>
/// Claims every relational adapter makes the same way, held once (TEST-0004 decision 8): the read-scope seam and its
/// fail-closed paths, scoped wipes, the container name-particle plane, raw predicates, the managed-map shapes, the
/// field-transform round trip and atomic batches. An adapter's own suite keeps only what is specific to its engine.
/// </summary>
public abstract partial class RelationalConformance<TFixture>
{
    /// <summary>A statement every engine answers with one row holding 1 (Firebird needs <c>FROM RDB$DATABASE</c>).</summary>
    protected virtual string ScalarOne => "SELECT 1";

    private static void Moderate(IServiceCollection services)
        => services.AddSingleton<IReadFilterContributor, RelationalReadScope.ModerationContributor>();

    private async Task WithReadScope(Func<Task> assertion, Action<IServiceCollection>? configure = null)
    {
        RequireBackingStore();
        await using var host = await Boot(configure ?? Moderate);
        using var _ = Lease(NewPartition());
        await assertion();
    }

    // ==================== Read scope (DATA-0106, NK-046) ====================

    [Fact(DisplayName = "Relational/read-scope: a non-equality read-filter contributor scopes Query and Count, and adds nothing for the moderator")]
    public Task ReadScope_scopes_query_and_count() => WithReadScope(RelationalReadScope.AssertQueryAndCountAreScoped);

    [Fact(DisplayName = "Relational/read-scope: a non-equality read-filter contributor IDOR-protects get-by-id and delete-by-id")]
    public Task ReadScope_protects_key_operations() => WithReadScope(RelationalReadScope.AssertKeyOperationsAreProtected);

    [Fact(DisplayName = "Relational/read-scope: a non-equality read-filter contributor scopes the mass-delete paths")]
    public Task ReadScope_scopes_mass_deletes() => WithReadScope(RelationalReadScope.AssertMassDeletesAreScoped);

    [Fact(DisplayName = "Relational/read-scope: a non-equality read-filter contributor scopes batch delete; the hidden id reports Missing")]
    public Task ReadScope_scopes_batch_delete() => WithReadScope(RelationalReadScope.AssertBatchDeleteIsScoped);

    [Fact(DisplayName = "Relational/read-scope: a remove-Lifecycle batch with invisible and missing ids deletes only the visible row and completes its handlers")]
    public async Task ReadScope_lifecycle_batch_with_invisible_and_missing_ids_completes()
    {
        RequireBackingStore();
        var before = new List<string>();
        var after = new List<string>();
        await using var host = await Boot(
            () => RelationalReadScope.DeclareLifecycle(before, after),
            static services => services.AddSingleton<IReadFilterContributor, RelationalReadScope.ModerationContributor>());
        using var _ = Lease(NewPartition());
        await RelationalReadScope.AssertLifecycleBatchCompletes(before, after);
    }

    [Fact(DisplayName = "Relational/read-scope: a read-filter contributor whose predicate the adapter cannot push fails closed (no in-memory residual leak)")]
    public Task ReadScope_unpushable_predicate_fails_closed()
        => WithReadScope(RelationalReadScope.AssertUnpushablePredicateFailsClosed,
            static services => services.AddSingleton<IReadFilterContributor, RelationalReadScope.UnpushableContributor>());

    [Fact(DisplayName = "Relational/read-scope: a pure predicate read-filter axis (no managed field) fails closed on raw query")]
    public Task ReadScope_pure_predicate_axis_fails_closed_on_raw_query()
        => WithReadScope(RelationalReadScope.AssertRawQueryFailsClosed,
            static services => services.AddSingleton<IReadFilterContributor, RelationalReadScope.TitleContributor>());

    [Fact(DisplayName = "Relational/read-scope: opaque SQL instructions fail closed under a read scope, as raw queries do (NK-046)")]
    public Task ReadScope_opaque_instructions_fail_closed()
        => WithReadScope(RelationalReadScope.AssertOpaqueInstructionsFailClosed,
            static services => services.AddSingleton<IReadFilterContributor, RelationalReadScope.TitleContributor>());

    [Fact(DisplayName = "Relational/read-scope: the Clear instruction fails closed under a read scope instead of wiping hidden rows (NK-046, NK-101)")]
    public Task ReadScope_clear_instruction_fails_closed() => WithReadScope(RelationalReadScope.AssertClearFailsClosed);

    [Fact(DisplayName = "Relational/read-scope: a Direct session refuses while a scope dimension value is bound (NK-046, NK-066)")]
    public async Task ReadScope_direct_session_refuses_under_a_bound_scope_dimension()
    {
        RequireBackingStore();
        await using var host = await Boot(RelationalReadScope.DeclareRegion);
        using var _ = Lease(NewPartition());
        await RelationalReadScope.AssertDirectSessionRefusesUnderABoundScope(host.Services, ScalarOne);
    }

    // ==================== Scoped wipes and container particle ====================

    [Fact(DisplayName = "Relational/scope: no scope sees every row, and a scoped RemoveAll removes only that scope's rows")]
    public async Task ManagedScope_host_sees_all_and_remove_all_is_scoped()
    {
        RequireBackingStore();
        await using var host = await Boot(ManagedFieldNoLeak.Declare);
        await ManagedFieldNoLeak.AssertHostSeesAllAndScopedRemoveAll();
    }

    [Fact(DisplayName = "Relational/scope: a separate-container name-particle axis isolates each tenant's rows by physical container")]
    public async Task ContainerParticle_isolates_by_physical_container()
    {
        RequireBackingStore();
        await using var host = await Boot(RelationalContainerScope.Declare);
        using var _ = Lease(NewPartition());
        await RelationalContainerScope.AssertIsolatesByPhysicalContainer();
    }

    // ==================== Raw predicates, mapped shapes, transform, batch ====================

    [Fact(DisplayName = "Relational/raw: raw predicates stay unbounded unless shaping requests a page")]
    public async Task RawPredicates_do_not_invent_a_default_page()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("raw-pagination-intent"));

        await RawPagingProbe.UpsertMany(Enumerable.Range(1, 75).Select(rank => new RawPagingProbe { Rank = rank }));

        var all = await Data<RawPagingProbe, string>.QueryRaw("1 = 1");
        var page = await Data<RawPagingProbe, string>.QueryRaw(
            "1 = 1",
            shaping: QueryDefinition.All.WithPagination(page: 2, pageSize: 7));

        all.Should().HaveCount(75);
        page.Should().HaveCount(7);
    }

    [Fact(DisplayName = "Relational/mapping: managed maps support object, composite and generated shapes, and refuse an ambient partition")]
    public async Task ManagedMaps_support_object_composite_and_generated_shapes()
    {
        RequireBackingStore();
        var run = RelationalMappedShapes.NewRun();
        var settings = RelationalMappedShapes.Settings(Fixture.SettingsForBoot(), Fixture.ConnectionString);
        await using var host = await Boot(settings, koan => RelationalMappedShapes.Declare(koan, run));
        await RelationalMappedShapes.AssertShapesRoundTrip();
    }

    [Fact(DisplayName = "Relational/transform: the field-transform round-trips, transformed at rest and restored on read")]
    public async Task FieldTransform_round_trips()
    {
        RequireBackingStore();
        var contributor = new FieldTransformRoundTrip.Contributor();
        await using var host = await Boot(services => FieldTransformRoundTrip.Register(services, contributor));
        await FieldTransformRoundTrip.AssertRoundTrip(contributor);
    }

    [Fact(DisplayName = "Relational/batch: batch operations apply atomically (add, update and delete in one save)")]
    public async Task Batch_operations_apply_atomically()
    {
        RequireBackingStore();
        await using var host = await Boot();
        var partition = NewPartition("batch");
        using var lease = Lease(partition);

        var toUpdate = await BatchProbe.Upsert(new BatchProbe { Name = "Widget", Quantity = 5 });
        var toDelete = await BatchProbe.Upsert(new BatchProbe { Name = "Spare", Quantity = 3 });

        var batch = BatchProbe.Batch();
        batch.Add(new BatchProbe { Name = "New", Quantity = 7 });
        batch.Update(toUpdate.Id, item => item.Quantity = 11);
        batch.Delete(toDelete.Id);

        var result = await batch.Save();
        result.Added.Should().Be(1);
        result.Updated.Should().Be(1);
        result.Deleted.Should().Be(1);

        var remaining = await BatchProbe.All(partition);
        remaining.Should().HaveCount(2);
        remaining.Should().ContainSingle(item => item.Name == "Widget" && item.Quantity == 11);
        remaining.Should().ContainSingle(item => item.Name == "New" && item.Quantity == 7);
    }
}

public sealed class RawPagingProbe : Entity
{
    public int Rank { get; set; }
}

public sealed class BatchProbe : Entity
{
    public string Name { get; set; } = "";
    public int Quantity { get; set; }
}
