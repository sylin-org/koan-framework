using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Koan.Core;
using Koan.Core.Context;
using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Bootstrap;
using Koan.Data.AI.Attributes;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Contracts.Categories;
using Microsoft.Extensions.Options;
using Koan.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Koan.AI.Initialization;
using Koan.Core.Ordering;
using Koan.Data.Core;  // For .Save() extension method
using Koan.Jobs;

namespace Koan.Data.AI.Initialization;

/// <summary>
/// Auto-registers [Embedding] and [MediaAnalysis] entities discovered via source-generated registries
/// and assembly scanning, wiring up entity lifecycle hooks.
/// Automatically configures embedding generation and media analysis on Save().
/// </summary>
// The width probe asks a live adapter, and AiModule.Start is what activates the provider plan. Without this
// ordering the probe runs against an empty registry and silently measures nothing.
[After(typeof(AiModule))]
public sealed class DataAiModule : KoanModule
{
    private const string ContextCaptureOperation = "embedding job context capture";
    private const string MediaContextCaptureOperation = "media analysis job context capture";
    private const string MediaAnalysisResultsContextKey = "koan:data:ai:media-analysis-results";
    private const string MediaAnalysisPriorStateContextKey = "koan:data:ai:media-analysis-prior-state";

    public override void Register(IServiceCollection services)
    {
        // Use source-generated registry populated at module initialization
        var embeddingTypes = EmbeddingRegistry.GetRegisteredTypes();

        // Register event hooks only for entity types with lifecycle enabled (attribute present)
        foreach (var entityType in embeddingTypes)
        {
            var metadata = EmbeddingMetadata.Resolve(entityType);
            if (metadata.LifecycleEnabled)
            {
                RegisterEmbeddingHooks(entityType);
            }

            // Reference = Intent: an Entity that declared its embedding model and width has said everything a
            // vector space needs, so contribute one rather than making the application restate it in a
            // composition callback. Vector cannot read [Embedding] (it does not reference this pillar), so the
            // contribution flows this way. An explicit declaration always outranks it.
            DeclareDerivedVectorSpace(services, entityType, metadata);
        }

        services.TryAddSingleton<MeasuredEmbeddingWidths>();
        services.TryAddSingleton<Koan.Data.Abstractions.IEntitySemanticSearchProvider, EntitySemanticSearchProvider>();

        // Register EmbeddingWorker as a hosted service (background worker)
        services.AddHostedService<Workers.EmbeddingWorker>();

        // Register EmbeddingWorkerOptions configuration
        services.AddOptions<EmbeddingWorkerOptions>()
            .BindConfiguration(Infrastructure.ConfigurationConstants.Keys.EmbeddingWorker)
            .ValidateDataAnnotations();

        // Register telemetry (singleton for metric collection)
        services.AddSingleton<Telemetry.EmbeddingTelemetry>();

        // Register health check
        services.AddHealthChecks()
            .AddCheck<Health.EmbeddingHealthCheck>("embeddings", tags: new[] { "ai", "embeddings", "ready" });

        // Registry already populated by generators; nothing else to track here

        // ============================================================
        // [MediaAnalysis] support
        // ============================================================

        // Scan loaded assemblies for [MediaAnalysis] and [Understand<T>] entities
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(static t => t is not null).Cast<Type>().ToArray();
            }
            catch
            {
                continue;
            }

            foreach (var type in types)
            {
                if (type is null || !type.IsClass || type.IsAbstract)
                {
                    continue;
                }

                var attr = type.GetCustomAttribute<MediaAnalysisAttribute>();
                if (attr != null)
                {
                    MediaAnalysisRegistry.Register(type, attr.Async);
                }
                else
                {
                    var understandInfo = InspectUnderstandAttributes(type);
                    if (understandInfo.HasUnderstand)
                    {
                        MediaAnalysisRegistry.Register(type, understandInfo.IsAsync);
                    }
                }
            }
        }

        // Discover and register [MediaAnalysis] entities
        var mediaTypes = MediaAnalysisRegistry.GetRegisteredTypes();
        foreach (var entityType in mediaTypes)
        {
            var metadata = MediaAnalysisMetadata.Resolve(entityType);
            if (metadata != null)
            {
                RegisterMediaAnalysisHooks(entityType);
            }
        }

        // Ensure Koan.Jobs is wired and contribute async [Embedding] / [MediaAnalysis] work types.
        services.AddKoanJobs();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IJobTypeContributor, DataAiJobTypeContributor>());

        // Register MediaAnalysisOptions configuration
        services.AddOptions<Options.MediaAnalysisOptions>()
            .BindConfiguration(Infrastructure.ConfigurationConstants.Keys.MediaAnalysisWorker)
            .ValidateDataAnnotations();

        // Register media analysis health check
        services.AddHealthChecks()
            .AddCheck<Health.MediaAnalysisHealthCheck>("media-analysis", tags: new[] { "ai", "media", "ready" });
    }

    public override void Report(Koan.Core.Provenance.ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);

        var registeredTypes = EmbeddingRegistry.GetRegisteredTypes();
        var syncCount = registeredTypes.Count(t => !EmbeddingMetadata.Resolve(t).Async);
        var asyncCount = registeredTypes.Count(t => EmbeddingMetadata.Resolve(t).Async);

        module.AddNote($"Registered {registeredTypes.Count} auto-embedding entities ({syncCount} sync, {asyncCount} async)");

        foreach (var type in registeredTypes.OrderBy(t => t.Name))
        {
            var metadata = EmbeddingMetadata.Resolve(type);
            var mode = metadata.Template != null ? "Template" :
                       metadata.Properties.Length > 0 && metadata.Policy == EmbeddingPolicy.Explicit ? "Properties" :
                       metadata.Policy.ToString();

            module.AddNote($"  • {type.Name}: {mode}, {metadata.Properties.Length} properties" +
                          (metadata.Async ? " [async queue]" : ""));
        }

        // Media analysis entities
        var mediaTypes = MediaAnalysisRegistry.GetRegisteredTypes();
        if (mediaTypes.Any())
        {
            module.AddNote($"Registered {mediaTypes.Count} media-analysis entities");
            foreach (var type in mediaTypes.OrderBy(t => t.Name))
            {
                var meta = MediaAnalysisMetadata.Resolve(type);
                if (meta != null)
                    module.AddNote($"  • {type.Name}: modes={meta.Analysis}, version={meta.Version}" +
                                  (meta.Async ? " [async]" : " [sync]"));
            }
        }
    }

    /// <summary>
    /// Derives the Entity's vector space from its <c>[Embedding]</c> declaration, resolving the width through
    /// Koan's layered defaults — most local wins:
    /// <list type="number">
    ///   <item><description><c>[Embedding(Dimensions = ...)]</c> on the Entity — local.</description></item>
    ///   <item><description><c>Koan:Ai:Embed:Dimensions</c> — global.</description></item>
    ///   <item><description>whatever the elected adapter reports for its embedding capability — the floor.</description></item>
    /// </list>
    /// Nothing is invented: when no layer supplies a width, no space is derived and the Vector pillar keeps its
    /// corrective, because a wrong width fails on the first embed rather than at composition.
    /// </summary>
    private static void DeclareDerivedVectorSpace(IServiceCollection services, Type entityType, EmbeddingMetadata metadata)
    {
        services.ContributeVectorSpace(entityType, provider =>
        {
            var (dimensions, model) = ResolveEmbeddingSpec(metadata, provider);
            if (dimensions <= 0) return null;
            return new VectorSpacePlan(
                source: "Default",
                name: entityType.Name,
                dimensions: dimensions,
                metric: VectorMetric.Cosine,
                visibility: VectorVisibility.Session,
                model: model);
        });
    }

    private static (int Dimensions, string? Model) ResolveEmbeddingSpec(EmbeddingMetadata metadata, IServiceProvider? provider)
    {
        var configured = EmbedCategory(provider);
        var explicitModel = metadata.Model ?? configured?.Model;
        var (adapterDims, adapterModel) = AdapterEmbeddingSpec(provider, explicitModel);

        var dimensions = metadata.Dimensions > 0
            ? metadata.Dimensions                                                          // local
            : configured?.Dimensions is > 0
                ? configured.Dimensions.Value                                              // global
                : adapterDims;                                                             // adapter floor

        return (dimensions, explicitModel ?? adapterModel);
    }

    private static AiCategoryOptions? EmbedCategory(IServiceProvider? provider) =>
        provider?.GetService<IOptions<AiOptions>>()?.Value?.Embed;

    /// <summary>The lowest layer: what the elected embedding source reports for its embedding capability.</summary>
    private static (int Dimensions, string? Model) AdapterEmbeddingSpec(IServiceProvider? provider, string? model)
    {
        var measured = provider?.GetService<MeasuredEmbeddingWidths>()?.Get(model) ?? 0;

        var rawSources = provider?.GetService<IAiSourceRegistry>()?.GetSourcesWithCapability("Embedding");
        if (rawSources is null) return (measured, null);

        var ordered = OrderEmbeddingSources(rawSources, provider?.GetService<IAiEndpointCatalog>());
        string? electedModel = null;

        foreach (var source in ordered)
        {
            if (!TryGetEmbeddingCapability(source, out var capability)) continue;
            if (electedModel is null && !string.IsNullOrWhiteSpace(capability.Model))
            {
                electedModel = capability.Model;
            }

            if (capability.Dimensions <= 0) continue;
            // When the Entity or config named a model, only a source serving that model may speak for its width.
            if (!string.IsNullOrWhiteSpace(model) &&
                !string.Equals(capability.Model, model, StringComparison.OrdinalIgnoreCase)) continue;
            return (capability.Dimensions, capability.Model);
        }

        return (measured, electedModel);
    }

    private static int AdapterDimensions(IServiceProvider? provider, string? model)
        => AdapterEmbeddingSpec(provider, model).Dimensions;

    private static IReadOnlyList<AiSourceDefinition> OrderEmbeddingSources(
        IReadOnlyCollection<AiSourceDefinition> sources,
        IAiEndpointCatalog? catalog)
    {
        var ordered = sources
            .Where(static s => s.IsEnabled)
            .OrderByDescending(static s => s.Priority)
            .ThenBy(static s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var pinned = catalog?.GetSelectedSource("Embedding")
            ?? catalog?.GetSelectedSource(AiCapability.Embed)
            ?? catalog?.SelectedSourceId;

        if (!string.IsNullOrWhiteSpace(pinned))
        {
            var idx = ordered.FindIndex(s => string.Equals(s.Name, pinned.Trim(), StringComparison.OrdinalIgnoreCase));
            if (idx > 0)
            {
                var preferred = ordered[idx];
                ordered.RemoveAt(idx);
                ordered.Insert(0, preferred);
            }
        }

        return ordered;
    }

    private static bool TryGetEmbeddingCapability(AiSourceDefinition source, out AiCapabilityConfig capability)
    {
        if (source.Capabilities.TryGetValue("Embedding", out capability!))
        {
            return true;
        }

        return source.Capabilities.TryGetValue(AiCapability.Embed, out capability!);
    }

    /// <summary>
    /// Ask each embedding model how wide its vectors are, once, so an application need not say. This is the
    /// floor of the layered default: an Entity that declares <c>Dimensions</c>, or a configured
    /// <c>Koan:Ai:Embed:Dimensions</c>, is never probed for.
    /// </summary>
    public override async Task Start(IServiceProvider services, CancellationToken ct)
    {
        var widths = services.GetService<MeasuredEmbeddingWidths>();
        if (widths is null) return;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("Koan.Data.AI");
        var configured = services.GetService<IOptions<AiOptions>>()?.Value?.Embed;

        foreach (var model in EmbeddingRegistry.GetRegisteredTypes()
                     .Select(EmbeddingMetadata.Resolve)
                     .Where(metadata => metadata.Dimensions <= 0 && (configured?.Dimensions ?? 0) <= 0)
                     .Select(metadata => metadata.Model)
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .ToArray())
        {
            if (widths.Knows(model) || AdapterDimensions(services, model) > 0) continue;
            try
            {
                var probe = model is null
                    ? await Ai.Embed("koan embedding width probe", ct).ConfigureAwait(false)
                    : await Ai.Embed("koan embedding width probe", new EmbedOptions { Model = model }, ct).ConfigureAwait(false);
                widths.Record(model, probe.Length);
                logger?.LogInformation(
                    "Embedding width measured: model={Model}; dimensions={Dimensions}. Vector spaces for entities that " +
                    "declare no width use this.", model ?? "(configured default)", probe.Length);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // Not fatal: an application that cannot embed cannot search either, and the Vector pillar's
                // corrective says so at the point of use rather than failing every boot.
                logger?.LogInformation(
                    "Embedding width for model '{Model}' could not be measured ({Reason}). Declare it with " +
                    "[Embedding(Dimensions = ...)] or Koan:Ai:Embed:Dimensions if this Entity needs a vector space.",
                    model ?? "(configured default)", error.Message);
            }
        }
    }

    /// <summary>
    /// Registers the typed host-owned lifecycle contribution for a discovered entity type.
    /// </summary>
    [RequiresUnreferencedCode("Embedding hooks use reflection against entity lifecyle APIs.")]
    [RequiresDynamicCode("Embedding hooks create closed generic delegates at runtime.")]
    private static void RegisterEmbeddingHooks([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)] Type entityType)
    {
        if (!Koan.Data.Core.Model.EntityShape.TryFor(entityType, out var shape))
        {
            throw new InvalidOperationException(
                $"Type {entityType.Name} has [Embedding] attribute but is not a Koan Entity. " +
                $"Only entity types can use automatic embedding generation.");
        }

        // Check if entity uses string keys (VectorData<T> requires IEntity<string>)
        if (shape.KeyType != typeof(string))
        {
            throw new InvalidOperationException(
                $"Type {entityType.Name} has [Embedding] attribute but uses {shape.KeyType.Name} keys. " +
                $"Automatic embedding generation currently only supports string keys (Entity or Entity<string>). " +
                $"Remove [Embedding] attribute or change to string-based keys.");
        }

        CloseRegistration(nameof(RegisterEmbeddingHook), entityType);
    }

    /// <summary>
    /// Registers AfterUpsert hook for media analysis on the specified entity type.
    /// Same reflection pattern as <see cref="RegisterEmbeddingHooks"/>.
    /// </summary>
    [RequiresUnreferencedCode("Media analysis hooks use reflection against entity lifecycle APIs.")]
    [RequiresDynamicCode("Media analysis hooks create closed generic delegates at runtime.")]
    private static void RegisterMediaAnalysisHooks([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicProperties | DynamicallyAccessedMemberTypes.PublicMethods)] Type entityType)
    {
        if (!Koan.Data.Core.Model.EntityShape.TryFor(entityType, out var shape))
        {
            throw new InvalidOperationException(
                $"Type {entityType.Name} has [MediaAnalysis] or [Understand<T>] attribute but is not a Koan Entity.");
        }

        if (shape.KeyType != typeof(string))
        {
            throw new InvalidOperationException(
                $"Type {entityType.Name} has [MediaAnalysis] or [Understand<T>] attribute but uses {shape.KeyType.Name} keys. " +
                $"Media analysis currently only supports string keys.");
        }

        CloseRegistration(nameof(RegisterMediaAnalysisHook), entityType);
    }

    private static void CloseRegistration(string methodName, Type entityType)
    {
        var method = typeof(DataAiModule).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"Lifecycle registration method '{methodName}' was not found.");
        method.MakeGenericMethod(entityType).Invoke(null, null);
    }

    private static void RegisterEmbeddingHook<TEntity>()
        where TEntity : class, Koan.Data.Abstractions.IEntity<string>
        => Koan.Data.Core.Model.EntityShape<TEntity>.Current.Lifecycle.AfterUpsert(EmbeddingHookAsync<TEntity>);

    private static void RegisterMediaAnalysisHook<TEntity>()
        where TEntity : class, Koan.Data.Abstractions.IEntity<string>
    {
        var lifecycle = Koan.Data.Core.Model.EntityShape<TEntity>.Current.Lifecycle;
        lifecycle.BeforeUpsert(MediaAnalysisBeforeUpsertAsync<TEntity>);
        lifecycle.AfterUpsert(MediaAnalysisAfterUpsertAsync<TEntity>);
    }

    /// <summary>
    /// Runs synchronous <c>[MediaAnalysis(Async = false)]</c> before persistence so analyzed properties
    /// are mutated on <c>ctx.Current</c> ahead of the single entity write (never re-saving in <c>AfterUpsert</c>).
    /// </summary>
    private static async ValueTask<Koan.Data.Core.Lifecycle.EntityLifecycleResult> MediaAnalysisBeforeUpsertAsync<TEntity>(
        Koan.Data.Core.Lifecycle.EntityLifecycleContext<TEntity> ctx)
        where TEntity : class, Koan.Data.Abstractions.IEntity<string>
    {
        if (MediaAnalysisReentrancyGuard.IsSuppressed)
            return ctx.Proceed();

        var metadata = MediaAnalysisMetadata.Resolve<TEntity>();
        if (metadata is null || metadata.Async)
            return ctx.Proceed();

        var entity = ctx.Current;
        MediaAnalysisState<TEntity>? state = null;
        if (!string.IsNullOrWhiteSpace(entity.Id))
        {
            var stateId = MediaAnalysisState<TEntity>.MakeId(entity.Id);
            state = await MediaAnalysisState<TEntity>.Get(stateId, ctx.CancellationToken);
            if (state is not null && state.AnalyzedVersion >= metadata.Version && state.Status == MediaAnalysisStatus.Completed)
                return ctx.Proceed();
        }

        var bytes = await EntityAi.ExtractBytesAsync(entity, ctx.CancellationToken).ConfigureAwait(false);
        if ((bytes is null || bytes.Length == 0) && metadata.UnderstandTargets.Count == 0)
            return ctx.Proceed();

        var results = await Workers.MediaAnalysisExecutor.Execute(entity, metadata, bytes, ctx.CancellationToken);
        ctx.Items[MediaAnalysisResultsContextKey] = results;
        ctx.Items[MediaAnalysisPriorStateContextKey] = state;
        return ctx.Proceed();
    }

    /// <summary>
    /// Persists <see cref="MediaAnalysisState{TEntity}"/> after upsert for synchronous analysis, or queues
    /// a <see cref="MediaAnalysisJob{TEntity}"/> through <c>Koan.Jobs</c> for asynchronous analysis.
    /// </summary>
    private static async ValueTask MediaAnalysisAfterUpsertAsync<TEntity>(
        Koan.Data.Core.Lifecycle.EntityLifecycleContext<TEntity> ctx)
        where TEntity : class, Koan.Data.Abstractions.IEntity<string>
    {
        if (MediaAnalysisReentrancyGuard.IsSuppressed)
            return;

        var metadata = MediaAnalysisMetadata.Resolve<TEntity>();
        if (metadata is null)
            return;

        var entity = ctx.Current;
        var stateId = MediaAnalysisState<TEntity>.MakeId(entity.Id);

        if (!metadata.Async)
        {
            if (!ctx.Items.TryGetValue(MediaAnalysisResultsContextKey, out var rawResults)
                || rawResults is not Dictionary<Attributes.MediaAnalysis, ModeStatus> results)
            {
                return;
            }

            ctx.Items.TryGetValue(MediaAnalysisPriorStateContextKey, out var priorRaw);
            var priorState = priorRaw as MediaAnalysisState<TEntity>;
            var completedState = new MediaAnalysisState<TEntity>
            {
                Id = stateId,
                EntityId = entity.Id,
                Status = MediaAnalysisState<TEntity>.EvaluateOverallStatus(results),
                AnalyzedVersion = metadata.Version,
                AttemptCount = (priorState?.AttemptCount ?? 0) + 1,
                LastAttemptAt = DateTimeOffset.UtcNow,
                CompletedAt = DateTimeOffset.UtcNow,
                ModeStatuses = results,
            };
            await completedState.Save(ctx.CancellationToken);
            return;
        }

        var state = await MediaAnalysisState<TEntity>.Get(stateId, ctx.CancellationToken);
        if (state is not null && state.AnalyzedVersion >= metadata.Version && state.Status == MediaAnalysisStatus.Completed)
            return;

        var queuedState = new MediaAnalysisState<TEntity>
        {
            Id = stateId,
            EntityId = entity.Id,
            Status = MediaAnalysisStatus.Queued,
            AnalyzedVersion = 0,
            AttemptCount = state?.AttemptCount ?? 0,
        };
        await queuedState.Save(ctx.CancellationToken);

        await QueueMediaAnalysisJobAsync(entity, metadata.Version, ctx.CancellationToken);
    }

    private static async ValueTask QueueMediaAnalysisJobAsync<TEntity>(
        TEntity entity,
        int targetVersion,
        CancellationToken ct)
        where TEntity : class, Koan.Data.Abstractions.IEntity<string>
    {
        var mediaOptions = AppHost.Current?.GetService(typeof(IOptions<Options.MediaAnalysisOptions>)) as IOptions<Options.MediaAnalysisOptions>;
        if (mediaOptions is { Value.Enabled: false })
            return;

        var registry = AppHost.GetRequiredService<KoanContextCarrierRegistry>(MediaContextCaptureOperation);
        var ambient = registry.Capture();
        var carrierBag = ambient is null ? null : new Dictionary<string, string>(ambient);

        var jobId = MediaAnalysisJob<TEntity>.MakeId(entity.Id, carrierBag);
        var existingJob = await MediaAnalysisJob<TEntity>.Get(jobId, ct);

        MediaAnalysisJob<TEntity> job;
        if (existingJob is not null)
        {
            existingJob.TargetVersion = targetVersion;
            existingJob.AmbientCarrier = carrierBag;
            existingJob.Status = MediaAnalysisStatus.Queued;
            existingJob.Error = null;
            existingJob.CompletedAt = null;
            await existingJob.Save(ct);
            job = existingJob;
        }
        else
        {
            job = new MediaAnalysisJob<TEntity>
            {
                Id = jobId,
                EntityId = entity.Id,
                TargetVersion = targetVersion,
                Status = MediaAnalysisStatus.Queued,
                CreatedAt = DateTimeOffset.UtcNow,
                AmbientCarrier = carrierBag,
            };
        }

        if (AppHost.Current?.GetService(typeof(IJobCoordinator)) is IJobCoordinator coordinator)
        {
            await coordinator.SubmitAsync(job, "", null, ct);
        }
        else if (existingJob is null)
        {
            await job.Save(ct);
        }
    }

    /// <summary>
    /// Entity lifecycle hook that generates and stores embeddings after upsert.
    /// </summary>
    private static async ValueTask EmbeddingHookAsync<TEntity>(Koan.Data.Core.Lifecycle.EntityLifecycleContext<TEntity> ctx)
        where TEntity : class, Koan.Data.Abstractions.IEntity<string>
    {
        var entity = ctx.Current;
        var metadata = EmbeddingMetadata.Resolve<TEntity>();

        var content = EmbeddingWriter.Describe(entity, metadata);

        // Load existing embedding state (if any)
        var stateId = EmbeddingState<TEntity>.MakeId(entity.Id);
        var state = await EmbeddingState<TEntity>.Get(stateId, ctx.CancellationToken);

        // Skip if signature unchanged (content hasn't changed)
        if (state != null && state.ContentSignature == content.Signature)
        {
            return;
        }

        if (metadata.Async)
        {
            // Queue for background processing (Phase 3)
            await QueueEmbeddingJobAsync(entity, content.Signature, ctx.CancellationToken);
            return;
        }

        if (EntityContext.UncommittedScope is { } uncommitted)
        {
            var registry = AppHost.Current?.GetService(typeof(KoanContextCarrierRegistry)) as KoanContextCarrierRegistry;
            var captured = registry?.Capture();
            uncommitted.AfterCommit(async token =>
            {
                using var scope = captured is { Count: > 0 } && registry is not null
                    ? registry.Restore(captured, ContextIngressTrust.HostTrusted)
                    : null;
                await EmbeddingWriter.Write(entity, metadata, content, ct: token).ConfigureAwait(false);
            });
            return;
        }

        await EmbeddingWriter.Write(
            entity,
            metadata,
            content,
            ct: ctx.CancellationToken).ConfigureAwait(false);
    }

    private static async ValueTask QueueEmbeddingJobAsync<TEntity>(
        TEntity entity,
        string signature,
        CancellationToken ct)
        where TEntity : class, Koan.Data.Abstractions.IEntity<string>
    {
        // Snapshot the Koan context (tenant + access subject) at enqueue. This hook runs inside the caller's Save,
        // so the captured context is exactly the scope the entity lives in. The global worker has no context of its
        // own; resolving the required registry through AppHost makes an incomplete composition fail loudly here.
        var registry = AppHost.GetRequiredService<KoanContextCarrierRegistry>(ContextCaptureOperation);
        var ambient = registry.Capture();
        var carrierBag = ambient is null ? null : new Dictionary<string, string>(ambient);

        var workerOptions = AppHost.Current?.GetService(typeof(IOptions<EmbeddingWorkerOptions>)) as IOptions<EmbeddingWorkerOptions>;
        var coordinator = workerOptions is { Value.Enabled: false }
            ? null
            : AppHost.Current?.GetService(typeof(IJobCoordinator)) as IJobCoordinator;
        var submitViaJobs = coordinator is not null;

        // Check if job already exists for this entity
        var jobId = EmbedJob<TEntity>.MakeId(entity.Id, carrierBag);
        var existingJob = await EmbedJob<TEntity>.Get(jobId, ct);

        if (existingJob != null)
        {
            // Update existing job with new content if signature changed
            if (existingJob.ContentSignature != signature)
            {
                existingJob.ContentSignature = signature;
                existingJob.AmbientCarrier = carrierBag;   // re-capture: the enqueuing ambient is the authoritative one

                // Reset retry count if content changed
                existingJob.RetryCount = 0;
                existingJob.Error = null;
                existingJob.NextRetryAt = null;
                existingJob.Owner = null;
                existingJob.LeaseUntil = null;
                existingJob.IsJobsManaged = submitViaJobs;

                // If job was completed/failed, reset to pending
                if (existingJob.Status != EmbedJobStatus.Pending &&
                    existingJob.Status != EmbedJobStatus.Processing)
                {
                    existingJob.Status = EmbedJobStatus.Pending;
                    existingJob.StartedAt = null;
                    existingJob.CompletedAt = null;
                }

                await existingJob.Save(ct);
                if (coordinator is not null)
                {
                    await coordinator.SubmitAsync(existingJob, "", null, ct);
                }
            }
            // If signature unchanged and job is pending/processing, do nothing
            return;
        }

        // Create new job
        var job = new EmbedJob<TEntity>
        {
            Id = jobId,
            EntityId = entity.Id,
            ContentSignature = signature,
            Status = EmbedJobStatus.Pending,
            CreatedAt = DateTimeOffset.UtcNow,
            AmbientCarrier = carrierBag,
            IsJobsManaged = submitViaJobs,
        };

        if (coordinator is not null)
        {
            await coordinator.SubmitAsync(job, "", null, ct);
        }
        else
        {
            await job.Save(ct);
        }
    }

    private static (bool HasUnderstand, bool IsAsync) InspectUnderstandAttributes(Type type)
    {
        var hasUnderstand = false;
        var isAsync = false;

        foreach (var rawAttr in type.GetCustomAttributes(inherit: true))
        {
            var attrType = rawAttr.GetType();
            if (!attrType.IsGenericType || attrType.GetGenericTypeDefinition() != typeof(UnderstandAttribute<>))
            {
                continue;
            }

            hasUnderstand = true;
            if (attrType.GetProperty(nameof(UnderstandAttribute<object>.Async))?.GetValue(rawAttr) is true)
            {
                isAsync = true;
            }
        }

        return (hasUnderstand, isAsync);
    }

    private sealed class DataAiJobTypeContributor : IJobTypeContributor
    {
        public IEnumerable<Type> GetWorkTypes(IServiceProvider services)
        {
            yield return typeof(Koan.AI.PlaybookJob);

            foreach (var entityType in EmbeddingRegistry.AsyncEntityTypes)
            {
                if (Koan.Data.Core.Model.EntityShape.TryFor(entityType, out var shape) && shape.KeyType == typeof(string))
                    yield return typeof(EmbedJob<>).MakeGenericType(entityType);
            }

            foreach (var entityType in MediaAnalysisRegistry.AsyncEntityTypes)
            {
                if (Koan.Data.Core.Model.EntityShape.TryFor(entityType, out var shape) && shape.KeyType == typeof(string))
                    yield return typeof(MediaAnalysisJob<>).MakeGenericType(entityType);
            }
        }
    }

}
