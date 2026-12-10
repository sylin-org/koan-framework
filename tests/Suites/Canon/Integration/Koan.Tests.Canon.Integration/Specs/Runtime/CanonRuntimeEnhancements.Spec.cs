using Koan.Canon.Internal;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Canon.Unit.Specs.Runtime;

public sealed class CanonRuntimeEnhancementsSpec
{
    [Fact]
    public async Task CanonModule_contributes_stage_jobs_without_removing_app_jobs()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKoanJobs();
        services.AddSingleton<IJobTypeContributor>(new AppTestJobContributor());

        var module = new CanonModule();
        module.Register(services);

        await using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<JobTypeRegistry>();

        registry.Get(typeof(AppTestJob).FullName!).Should().NotBeNull(
            "CanonModule must contribute CanonStage<T> via IJobTypeContributor rather than replacing JobTypeRegistry");
    }

    [Fact]
    public async Task CanonRuntime_invokes_gateway_observers_on_all_outcome_paths_and_outside_commit_try_blocks()
    {
        var committed = new List<CanonizationResult<ObservedCanon>>();
        var parked = new List<CanonizationResult<ObservedCanon>>();
        var failed = new List<CanonizationResult<ObservedCanon>>();
        var observerThrows = false;

        var gateways = CanonIntakeSpec.Declared(() => ObservedCanon.Canon
            .OnCommitted(r => committed.Add(r))
            .OnParked(r => parked.Add(r))
            .OnFailed(r => failed.Add(r))
            .OnCommitted(_ =>
            {
                if (observerThrows) throw new ApplicationException("observer boom");
            }));

        // 1. StageOnly -> Parked
        var persistence = new MemoryPersistence();
        var stageRuntime = new CanonRuntimeBuilder()
            .UsePersistence(persistence)
            .UseGateways(gateways)
            .ConfigurePipeline<ObservedCanon>(_ => { })
            .Build();
        await stageRuntime.Canonize(
            new ObservedCanon { Email = "stage@example.com" },
            CanonizationOptions.Default.WithStageBehavior(CanonStageBehavior.StageOnly));
        parked.Should().ContainSingle();

        // 2. No-steps fast path -> Canonized
        var noStepsRuntime = new CanonRuntimeBuilder()
            .UsePersistence(persistence)
            .UseGateways(gateways)
            .Build();
        await noStepsRuntime.Canonize(new ObservedCanon { Email = "fast@example.com" });
        committed.Should().ContainSingle();

        // 3. Terminal phase event -> Failed
        var failedRuntime = new CanonRuntimeBuilder()
            .UsePersistence(persistence)
            .UseGateways(gateways)
            .ConfigurePipeline<ObservedCanon>(p => p.AddStep(CanonPipelinePhase.Validation, (ctx, _) =>
                ValueTask.FromResult<CanonizationEvent?>(new CanonizationEvent
                {
                    Phase = CanonPipelinePhase.Validation,
                    StageStatus = CanonStageStatus.Failed,
                    Message = "rejected"
                })))
            .Build();
        await failedRuntime.Canonize(new ObservedCanon { Email = "bad@example.com" });
        failed.Should().ContainSingle();

        // 4. Full pipeline commit -> Canonized, and observer exception is NOT miswrapped as CommitFailure
        var fullRuntime = new CanonRuntimeBuilder()
            .UsePersistence(persistence)
            .UseGateways(gateways)
            .ConfigurePipeline<ObservedCanon>(p => p.AddStep(CanonPipelinePhase.Intake, (_, _) => ValueTask.CompletedTask))
            .Build();
        await fullRuntime.Canonize(new ObservedCanon { Email = "full@example.com" });
        committed.Should().HaveCount(2);

        observerThrows = true;
        var act = () => fullRuntime.Canonize(new ObservedCanon { Email = "boom@example.com" });
        await act.Should().ThrowAsync<ApplicationException>()
            .WithMessage("observer boom");
    }

    [Fact]
    public async Task Identity_union_marks_absorbed_losers_as_Superseded_in_persistence()
    {
        var entityType = typeof(UnionCanon).FullName ?? typeof(UnionCanon).Name;

        var winner = new UnionCanon { Id = "canon-alpha", Email = "a@example.com" };
        winner.Metadata.AssignCanonicalId("canon-alpha");

        var loser = new UnionCanon { Id = "canon-zeta", Email = "b@example.com" };
        loser.Metadata.AssignCanonicalId("canon-zeta");

        var persistence = new MemoryPersistence();
        await persistence.PersistCanonical(winner, CancellationToken.None);
        await persistence.PersistCanonical(loser, CancellationToken.None);

        var emailIndex = new CanonIndex
        {
            EntityType = entityType,
            Key = "Email=a@example.com",
            Kind = CanonIndexKeyKind.Aggregation
        };
        emailIndex.Update("canon-alpha", "crm", null);
        await persistence.UpsertIndex(emailIndex, CancellationToken.None);

        var phoneIndex = new CanonIndex
        {
            EntityType = entityType,
            Key = "Phone=555-0100",
            Kind = CanonIndexKeyKind.Aggregation
        };
        phoneIndex.Update("canon-zeta", "erp", null);
        await persistence.UpsertIndex(phoneIndex, CancellationToken.None);

        var runtime = new CanonRuntimeBuilder()
            .UsePersistence(persistence)
            .ConfigurePipeline<UnionCanon>(_ => { })
            .Build();

        var result = await runtime.Canonize(new UnionCanon
        {
            Email = "a@example.com",
            Phone = "555-0100"
        });

        result.Canonical.Id.Should().Be("canon-alpha");

        var persistedLoser = await persistence.GetCanonical<UnionCanon>("canon-zeta", CancellationToken.None);
        persistedLoser.Should().NotBeNull();
        persistedLoser!.State.Lifecycle.Should().Be(CanonLifecycle.Superseded);
        persistedLoser.Metadata.Lineage.Changes.Should().Contain(change =>
            change.Kind == CanonLineageChangeKind.SupersededBy && change.RelatedId == "canon-alpha");
    }

    [Fact]
    public async Task Identity_union_unions_by_default_for_a_model_without_the_hold_switch()
    {
        var persistence = await SeedTwoRecords<UnionCanon>();
        var runtime = new CanonRuntimeBuilder().UsePersistence(persistence).ConfigurePipeline<UnionCanon>(_ => { }).Build();

        var result = await runtime.Canonize(new UnionCanon { Email = "a@example.com", Phone = "555-0100" });

        result.Outcome.Should().NotBe(CanonizationOutcome.Parked);
        result.Canonical.Id.Should().Be("canon-alpha");
        var loser = await persistence.GetCanonical<UnionCanon>("canon-zeta", CancellationToken.None);
        loser!.State.Lifecycle.Should().Be(CanonLifecycle.Superseded);
    }

    [Fact]
    public async Task HoldOnUnion_holds_an_arrival_that_bridges_two_existing_records_and_leaves_both_unchanged()
    {
        var persistence = await SeedTwoRecords<HeldUnionCanon>();
        var runtime = new CanonRuntimeBuilder().UsePersistence(persistence).ConfigurePipeline<HeldUnionCanon>(_ => { }).Build();

        var result = await runtime.Canonize(new HeldUnionCanon { Email = "a@example.com", Phone = "555-0100" });

        result.Outcome.Should().Be(CanonizationOutcome.Parked);
        result.Events.Should().Contain(evt => evt.Phase == CanonPipelinePhase.Matching && evt.Reason == HoldReason.Refused);

        var alpha = await persistence.GetCanonical<HeldUnionCanon>("canon-alpha", CancellationToken.None);
        var zeta = await persistence.GetCanonical<HeldUnionCanon>("canon-zeta", CancellationToken.None);
        alpha!.State.Lifecycle.Should().NotBe(CanonLifecycle.Superseded);
        zeta!.State.Lifecycle.Should().NotBe(CanonLifecycle.Superseded);

        var entityType = typeof(HeldUnionCanon).FullName ?? typeof(HeldUnionCanon).Name;
        (await persistence.GetIndex(entityType, "Email=a@example.com", CancellationToken.None))!.CanonicalId.Should().Be("canon-alpha");
        (await persistence.GetIndex(entityType, "Phone=555-0100", CancellationToken.None))!.CanonicalId.Should().Be("canon-zeta");
    }

    [Fact]
    public async Task HoldOnUnion_still_merges_an_arrival_that_matches_one_existing_record()
    {
        var persistence = await SeedTwoRecords<HeldUnionCanon>();
        var runtime = new CanonRuntimeBuilder().UsePersistence(persistence).ConfigurePipeline<HeldUnionCanon>(_ => { }).Build();

        var result = await runtime.Canonize(new HeldUnionCanon { Email = "a@example.com" });

        result.Outcome.Should().NotBe(CanonizationOutcome.Parked);
        result.Canonical.Id.Should().Be("canon-alpha");
        var zeta = await persistence.GetCanonical<HeldUnionCanon>("canon-zeta", CancellationToken.None);
        zeta!.State.Lifecycle.Should().NotBe(CanonLifecycle.Superseded);
    }

    private static async Task<MemoryPersistence> SeedTwoRecords<TModel>()
        where TModel : CanonEntity, IUnionKeys, new()
    {
        var entityType = typeof(TModel).FullName ?? typeof(TModel).Name;
        var persistence = new MemoryPersistence();

        var winner = new TModel { Id = "canon-alpha" };
        winner.Email = "a@example.com";
        winner.Metadata.AssignCanonicalId("canon-alpha");
        var loser = new TModel { Id = "canon-zeta" };
        loser.Email = "b@example.com";
        loser.Metadata.AssignCanonicalId("canon-zeta");
        await persistence.PersistCanonical(winner, CancellationToken.None);
        await persistence.PersistCanonical(loser, CancellationToken.None);

        var emailIndex = new CanonIndex { EntityType = entityType, Key = "Email=a@example.com", Kind = CanonIndexKeyKind.Aggregation };
        emailIndex.Update("canon-alpha", "crm", null);
        await persistence.UpsertIndex(emailIndex, CancellationToken.None);

        var phoneIndex = new CanonIndex { EntityType = entityType, Key = "Phone=555-0100", Kind = CanonIndexKeyKind.Aggregation };
        phoneIndex.Update("canon-zeta", "erp", null);
        await persistence.UpsertIndex(phoneIndex, CancellationToken.None);

        return persistence;
    }

    private interface IUnionKeys
    {
        string Email { get; set; }
    }

    private sealed class AppTestJob : Entity, IKoanJob<AppTestJob>
    {
        public static Task Execute(AppTestJob job, JobContext ctx, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class AppTestJobContributor : IJobTypeContributor
    {
        public IEnumerable<Type> GetWorkTypes(IServiceProvider services) => [typeof(AppTestJob)];
    }

    private sealed class ObservedCanon : CanonEntity
    {
        [MatchKey]
        public string Email { get; set; } = "";
    }

    [Canon(HoldOnUnion = true)]
    private sealed class HeldUnionCanon : CanonEntity, IUnionKeys
    {
        [MatchKey]
        public string Email { get; set; } = "";

        [MatchKey]
        public string? Phone { get; set; }
    }

    private sealed class UnionCanon : CanonEntity, IUnionKeys
    {
        [MatchKey]
        public string Email { get; set; } = "";

        [MatchKey]
        public string? Phone { get; set; }
    }

    private sealed class MemoryPersistence : ICanonPersistence
    {
        private readonly Dictionary<string, CanonIndex> _indexes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, object> _canonicals = new(StringComparer.OrdinalIgnoreCase);

        public Task<TModel?> GetCanonical<TModel>(string canonicalId, CancellationToken cancellationToken)
            where TModel : CanonEntity, new()
            => Task.FromResult(_canonicals.TryGetValue(canonicalId, out var entity) ? (TModel?)entity : null);

        public Task<TModel> PersistCanonical<TModel>(TModel entity, CancellationToken cancellationToken)
            where TModel : CanonEntity, new()
        {
            _canonicals[entity.Id] = entity;
            return Task.FromResult(entity);
        }

        public Task<CanonStage<TModel>> PersistStage<TModel>(CanonStage<TModel> stage, CancellationToken cancellationToken)
            where TModel : CanonEntity, new()
            => Task.FromResult(stage);

        public Task<CanonIndex?> GetIndex(string entityType, string key, CancellationToken cancellationToken)
            => Task.FromResult(_indexes.TryGetValue($"{entityType}::{key}", out var index) ? index : null);

        public Task UpsertIndex(CanonIndex index, CancellationToken cancellationToken)
        {
            _indexes[$"{index.EntityType}::{index.Key}"] = index;
            return Task.CompletedTask;
        }
    }
}
