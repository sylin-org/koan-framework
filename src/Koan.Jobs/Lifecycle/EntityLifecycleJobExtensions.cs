using System.Diagnostics;
using System.Text.Json;
using Koan.Core.Context;
using Koan.Core.Hosting.App;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Outbox;
using Koan.Data.Core.Transactions;
using Koan.Jobs;
using Koan.Jobs.Infrastructure;
using Koan.Jobs.Outbox;

namespace Koan.Data.Core.Model;

/// <summary>
/// Commit-safe declarative job enqueue extensions on <see cref="EntityLifecycleBuilder{TEntity}"/> and
/// <see cref="EntityTransitionRuleBuilder{TEntity, TState}"/>.
/// </summary>
public static class EntityLifecycleJobExtensions
{
    extension<TEntity>(EntityLifecycleBuilder<TEntity> lifecycle) where TEntity : class, IEntity
    {
        /// <summary>
        /// Enqueues a <typeparamref name="TJob"/> produced by <paramref name="jobFactory"/> after an upsert of
        /// <typeparamref name="TEntity"/> (deferred until commit when inside an uncommitted transaction scope).
        /// </summary>
        public EntityLifecycleBuilder<TEntity> Enqueue<TJob>(
            Func<EntityLifecycleContext<TEntity>, TJob?> jobFactory,
            string action = "",
            TimeSpan? after = null)
            where TJob : Entity, IKoanJob<TJob>
        {
            ArgumentNullException.ThrowIfNull(jobFactory);
            return lifecycle.AfterUpsert(ctx => EnqueueFromContext(ctx, jobFactory, action, after));
        }
    }

    extension<TEntity, TState>(EntityTransitionRuleBuilder<TEntity, TState> rule) where TEntity : class, IEntity
    {
        /// <summary>
        /// Enqueues a <typeparamref name="TJob"/> produced by <paramref name="jobFactory"/> when this transition
        /// rule fires (deferred until commit when inside an uncommitted transaction scope).
        /// </summary>
        public EntityTransitionRuleBuilder<TEntity, TState> Enqueue<TJob>(
            Func<EntityLifecycleContext<TEntity>, TJob?> jobFactory,
            string action = "",
            TimeSpan? after = null)
            where TJob : Entity, IKoanJob<TJob>
        {
            ArgumentNullException.ThrowIfNull(jobFactory);
            return rule.AfterTransition(ctx => EnqueueFromContext(ctx, jobFactory, action, after));
        }
    }

    private static ValueTask EnqueueFromContext<TEntity, TJob>(
        EntityLifecycleContext<TEntity> ctx,
        Func<EntityLifecycleContext<TEntity>, TJob?> jobFactory,
        string action,
        TimeSpan? after)
        where TEntity : class, IEntity
        where TJob : Entity, IKoanJob<TJob>
    {
        var job = jobFactory(ctx);
        if (job is null) return ValueTask.CompletedTask;

        if (EntityContext.UncommittedScope is { } scope)
        {
            if (AppHost.Current?.GetService(typeof(KoanOutboxWriter)) is KoanOutboxWriter outboxWriter &&
                outboxWriter.ShouldUseOutbox(scope))
            {
                return EnqueueOutboxAsync(outboxWriter, scope, job, action, after, ctx.CancellationToken);
            }

            scope.AfterCommitWithContext(async token =>
            {
                var coordinator = AppHost.GetRequiredService<IJobCoordinator>(Constants.Operations.Submit);
                await coordinator.SubmitAsync(job, action, after, token).ConfigureAwait(false);
            });
            return ValueTask.CompletedTask;
        }

        return SubmitNowAsync(job, action, after, ctx.CancellationToken);
    }

    private static async ValueTask EnqueueOutboxAsync<TJob>(
        KoanOutboxWriter outboxWriter,
        ITransactionCoordinator scope,
        TJob job,
        string action,
        TimeSpan? after,
        CancellationToken ct)
        where TJob : Entity, IKoanJob<TJob>
    {
        var currentContext = EntityContext.Current;
        var carriers = AppHost.Current?.GetService(typeof(KoanContextCarrierRegistry)) is KoanContextCarrierRegistry registry
            && registry.Capture() is { Count: > 0 } captured
            ? new Dictionary<string, string>(captured, StringComparer.Ordinal)
            : null;

        var payload = new JobsOutboxPayload(
            WorkType: typeof(TJob).FullName ?? typeof(TJob).Name,
            JobJson: JsonSerializer.Serialize(job, KoanJson.WireOptions),
            Action: action ?? "",
            AfterTicks: after?.Ticks,
            CorrelationId: Activity.Current?.TraceId.ToString(),
            CapturedCarriers: carriers,
            RouteSource: currentContext?.Source,
            RouteAdapter: currentContext?.Adapter,
            RoutePartition: currentContext?.Partition);

        var payloadJson = JsonSerializer.Serialize(payload, KoanJson.WireOptions);
        await outboxWriter.EnqueueAsync(scope, JobsOutboxHandler.KindName, payloadJson, ct).ConfigureAwait(false);
    }

    private static async ValueTask SubmitNowAsync<TJob>(
        TJob job,
        string action,
        TimeSpan? after,
        CancellationToken ct)
        where TJob : Entity, IKoanJob<TJob>
    {
        var coordinator = AppHost.GetRequiredService<IJobCoordinator>(Constants.Operations.Submit);
        await coordinator.SubmitAsync(job, action, after, ct).ConfigureAwait(false);
    }
}
