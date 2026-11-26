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
        ObservedCanon.Canon.Reset();
        var committed = new List<CanonizationResult<ObservedCanon>>();
        var parked = new List<CanonizationResult<ObservedCanon>>();
        var failed = new List<CanonizationResult<ObservedCanon>>();

        ObservedCanon.Canon
            .OnCommitted(r => committed.Add(r))
            .OnParked(r => parked.Add(r))
            .OnFailed(r => failed.Add(r));

        try
        {
            // 1. StageOnly -> Parked
            var persistence = new MemoryPersistence();
            var stageRuntime = new CanonRuntimeBuilder()
                .UsePersistence(persistence)
                .ConfigurePipeline<ObservedCanon>(_ => { })
                .Build();
            await stageRuntime.Canonize(
                new ObservedCanon { Email = "stage@example.com" },
                CanonizationOptions.Default.WithStageBehavior(CanonStageBehavior.StageOnly));
            parked.Should().ContainSingle();

            // 2. No-steps fast path -> Canonized
            var noStepsRuntime = new CanonRuntimeBuilder()
                .UsePersistence(persistence)
                .Build();
            await noStepsRuntime.Canonize(new ObservedCanon { Email = "fast@example.com" });
            committed.Should().ContainSingle();

            // 3. Terminal phase event -> Failed
            var failedRuntime = new CanonRuntimeBuilder()
                .UsePersistence(persistence)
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
                .ConfigurePipeline<ObservedCanon>(p => p.AddStep(CanonPipelinePhase.Intake, (_, _) => ValueTask.CompletedTask))
                .Build();
            await fullRuntime.Canonize(new ObservedCanon { Email = "full@example.com" });
            committed.Should().HaveCount(2);

            ObservedCanon.Canon.OnCommitted(_ => throw new ApplicationException("observer boom"));
            var act = () => fullRuntime.Canonize(new ObservedCanon { Email = "boom@example.com" });
            await act.Should().ThrowAsync<ApplicationException>()
                .WithMessage("observer boom");
        }
        finally
        {
            ObservedCanon.Canon.Reset();
        }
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
        await persistence.PersistCanonicalAsync(winner, CancellationToken.None);
        await persistence.PersistCanonicalAsync(loser, CancellationToken.None);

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

        var persistedLoser = await persistence.GetCanonicalAsync<UnionCanon>("canon-zeta", CancellationToken.None);
        persistedLoser.Should().NotBeNull();
        persistedLoser!.State.Lifecycle.Should().Be(CanonLifecycle.Superseded);
        persistedLoser.Metadata.Lineage.Changes.Should().Contain(change =>
            change.Kind == CanonLineageChangeKind.SupersededBy && change.RelatedId == "canon-alpha");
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

    private sealed class UnionCanon : CanonEntity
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

        public Task<TModel?> GetCanonicalAsync<TModel>(string canonicalId, CancellationToken cancellationToken)
            where TModel : CanonEntity, new()
            => Task.FromResult(_canonicals.TryGetValue(canonicalId, out var entity) ? (TModel?)entity : null);

        public Task<TModel> PersistCanonicalAsync<TModel>(TModel entity, CancellationToken cancellationToken)
            where TModel : CanonEntity, new()
        {
            _canonicals[entity.Id] = entity;
            return Task.FromResult(entity);
        }

        public Task<CanonStage<TModel>> PersistStageAsync<TModel>(CanonStage<TModel> stage, CancellationToken cancellationToken)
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
