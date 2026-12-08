using System.Runtime.CompilerServices;
using Koan.Communication;
using Koan.Data.Abstractions;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Model;

/// <summary>
/// Delivers the type-scoped <c>Note.EventGateway.On&lt;OrderShipped&gt;(handler)</c> via a C# 14
/// static extension member - every Entity kind gains it when <c>Sylin.Koan.Communication</c> is
/// referenced, and it is absent without it (Reference = Intent). Thin router over
/// the host's <see cref="EventSubscriptionCatalog"/>. The instance-side <c>order.Events.Raise</c> is the
/// complementary raise operation.
/// </summary>
public static class EntityEventGatewayExtensions
{
    extension<T>(T) where T : class, IEntity
    {
        /// <summary>The type-scoped event gateway: subscribe to business events on this Entity kind
        /// with inline lambdas instead of handler classes, declared while the host composes.</summary>
        public static EventGateway<T> EventGateway => default;
    }
}

/// <summary>
/// Declarative lifecycle event emission helpers on <see cref="EntityLifecycleBuilder{TEntity}"/> so
/// entities inside <c>IConfiguredEntity.Configure()</c> can emit domain events on commit through
/// <c>Events.Raise</c> and the transaction outbox.
/// </summary>
public static class EntityLifecycleEventExtensions
{
    extension<TEntity>(EntityLifecycleBuilder<TEntity> lifecycle) where TEntity : class, IEntity
    {
        /// <summary>Emit a payloadless <typeparamref name="TEvent"/> after every committed upsert of <typeparamref name="TEntity"/>.</summary>
        public EntityLifecycleBuilder<TEntity> Emits<TEvent>(string? channel = null)
            where TEvent : class
            => lifecycle.AfterUpsert(async ctx =>
                await ctx.Current.Events.Raise<TEvent>(ctx.CancellationToken, channel).ConfigureAwait(false));

        /// <summary>Emit a <typeparamref name="TEvent"/> built from the upserted entity snapshot after commit (returning null skips emission).</summary>
        public EntityLifecycleBuilder<TEntity> Emits<TEvent>(Func<TEntity, TEvent?> factory, string? channel = null)
            where TEvent : class
        {
            ArgumentNullException.ThrowIfNull(factory);
            return lifecycle.AfterUpsert(async ctx =>
            {
                if (factory(ctx.Current) is { } details)
                {
                    await ctx.Current.Events.Raise(details, ctx.CancellationToken, channel).ConfigureAwait(false);
                }
            });
        }

        /// <summary>Emit a <typeparamref name="TEvent"/> built from the upsert lifecycle context after commit (returning null skips emission).</summary>
        [OverloadResolutionPriority(1)]
        public EntityLifecycleBuilder<TEntity> Emits<TEvent>(Func<EntityLifecycleContext<TEntity>, TEvent?> factory, string? channel = null)
            where TEvent : class
        {
            ArgumentNullException.ThrowIfNull(factory);
            return lifecycle.AfterUpsert(async ctx =>
            {
                if (factory(ctx) is { } details)
                {
                    await ctx.Current.Events.Raise(details, ctx.CancellationToken, channel).ConfigureAwait(false);
                }
            });
        }

        /// <summary>Emit a payloadless <typeparamref name="TEvent"/> after every committed removal of <typeparamref name="TEntity"/>.</summary>
        public EntityLifecycleBuilder<TEntity> EmitsOnRemove<TEvent>(string? channel = null)
            where TEvent : class
            => lifecycle.AfterRemove(async ctx =>
                await ctx.Current.Events.Raise<TEvent>(ctx.CancellationToken, channel).ConfigureAwait(false));

        /// <summary>Emit a <typeparamref name="TEvent"/> built from the removed entity snapshot after commit (returning null skips emission).</summary>
        public EntityLifecycleBuilder<TEntity> EmitsOnRemove<TEvent>(Func<TEntity, TEvent?> factory, string? channel = null)
            where TEvent : class
        {
            ArgumentNullException.ThrowIfNull(factory);
            return lifecycle.AfterRemove(async ctx =>
            {
                if (factory(ctx.Current) is { } details)
                {
                    await ctx.Current.Events.Raise(details, ctx.CancellationToken, channel).ConfigureAwait(false);
                }
            });
        }

        /// <summary>Emit a <typeparamref name="TEvent"/> built from the removal lifecycle context after commit (returning null skips emission).</summary>
        [OverloadResolutionPriority(1)]
        public EntityLifecycleBuilder<TEntity> EmitsOnRemove<TEvent>(Func<EntityLifecycleContext<TEntity>, TEvent?> factory, string? channel = null)
            where TEvent : class
        {
            ArgumentNullException.ThrowIfNull(factory);
            return lifecycle.AfterRemove(async ctx =>
            {
                if (factory(ctx) is { } details)
                {
                    await ctx.Current.Events.Raise(details, ctx.CancellationToken, channel).ConfigureAwait(false);
                }
            });
        }
    }

    extension<TEntity, TState>(EntityTransitionRuleBuilder<TEntity, TState> rule) where TEntity : class, IEntity
    {
        /// <summary>Emit a payloadless <typeparamref name="TEvent"/> after commit when this transition rule fires.</summary>
        public EntityTransitionRuleBuilder<TEntity, TState> Emits<TEvent>(string? channel = null)
            where TEvent : class
            => rule.AfterTransition(async ctx =>
                await ctx.Current.Events.Raise<TEvent>(ctx.CancellationToken, channel).ConfigureAwait(false));

        /// <summary>Emit a <typeparamref name="TEvent"/> built from the transition lifecycle context after commit when this transition rule fires (returning null skips emission).</summary>
        public EntityTransitionRuleBuilder<TEntity, TState> Emits<TEvent>(
            Func<EntityLifecycleContext<TEntity>, TEvent?> factory,
            string? channel = null)
            where TEvent : class
        {
            ArgumentNullException.ThrowIfNull(factory);
            return rule.AfterTransition(async ctx =>
            {
                if (factory(ctx) is { } details)
                {
                    await ctx.Current.Events.Raise(details, ctx.CancellationToken, channel).ConfigureAwait(false);
                }
            });
        }
    }
}
