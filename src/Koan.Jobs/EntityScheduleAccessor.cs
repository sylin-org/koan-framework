using System.Globalization;
using System.Linq.Expressions;
using Koan.Data.Abstractions;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;

namespace Koan.Jobs
{
    /// <summary>
    /// Type-scoped recurring schedule declaration surface exposed via <c>TEntity.Schedule</c>.
    /// </summary>
    public readonly struct EntityScheduleAccessor<TEntity>
        where TEntity : class, IEntity
    {
        /// <summary>
        /// Schedules <paramref name="action"/> to run against every entity matching <paramref name="where"/>
        /// on the specified cron expression or <see cref="TimeSpan"/> interval string.
        /// </summary>
        public EntityScheduleAccessor<TEntity> Every(
            string cronOrInterval,
            Expression<Func<TEntity, bool>> where,
            Func<TEntity, CancellationToken, Task> action,
            int batchSize = 100)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(cronOrInterval);
            ArgumentNullException.ThrowIfNull(where);
            ArgumentNullException.ThrowIfNull(action);
            if (batchSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(batchSize), "Batch size must be positive.");

            EntityScheduleRegistry.Register(new EntityScheduleEntry(
                Id: Guid.CreateVersion7().ToString("N"),
                EntityType: typeof(TEntity),
                Schedule: cronOrInterval.Trim(),
                ExecuteAsync: async (_, ct) =>
                {
                    var yielded = 0;
                    try
                    {
                        await foreach (var entity in EntityShape<TEntity>.Current.Ops
                            .QueryStream(where, batchSize, ct)
                            .ConfigureAwait(false))
                        {
                            yielded++;
                            await action(entity, ct).ConfigureAwait(false);
                        }

                        return;
                    }
                    catch (QueryStreamRejectedException) when (yielded == 0)
                    {
                        // Providers without ProviderBoundedPaging (InMemory, Json) reject QueryStream before yielding.
                    }

                    var items = await EntityShape<TEntity>.Current.Ops.Query(where, ct).ConfigureAwait(false);
                    foreach (var entity in items)
                    {
                        ct.ThrowIfCancellationRequested();
                        await action(entity, ct).ConfigureAwait(false);
                    }
                }));

            return this;
        }

        /// <summary>
        /// Schedules <paramref name="action"/> to run against every entity matching <paramref name="where"/>
        /// on the specified <see cref="TimeSpan"/> interval.
        /// </summary>
        public EntityScheduleAccessor<TEntity> Every(
            TimeSpan interval,
            Expression<Func<TEntity, bool>> where,
            Func<TEntity, CancellationToken, Task> action,
            int batchSize = 100)
        {
            if (interval <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(interval), "Schedule interval must be positive.");
            return Every(interval.ToString("c", CultureInfo.InvariantCulture), where, action, batchSize);
        }

        /// <summary>
        /// Schedules <paramref name="action"/> to run against every entity matching <paramref name="where"/>
        /// on the specified cron expression or <see cref="TimeSpan"/> interval string.
        /// </summary>
        public EntityScheduleAccessor<TEntity> Every(
            string cronOrInterval,
            Expression<Func<TEntity, bool>> where,
            Func<TEntity, Task> action,
            int batchSize = 100)
        {
            ArgumentNullException.ThrowIfNull(action);
            return Every(cronOrInterval, where, (entity, _) => action(entity), batchSize);
        }

        /// <summary>
        /// Schedules <paramref name="action"/> to run against every entity matching <paramref name="where"/>
        /// on the specified <see cref="TimeSpan"/> interval.
        /// </summary>
        public EntityScheduleAccessor<TEntity> Every(
            TimeSpan interval,
            Expression<Func<TEntity, bool>> where,
            Func<TEntity, Task> action,
            int batchSize = 100)
        {
            ArgumentNullException.ThrowIfNull(action);
            return Every(interval, where, (entity, _) => action(entity), batchSize);
        }

        /// <summary>
        /// Schedules a scoped <paramref name="run"/> callback on the specified cron expression or <see cref="TimeSpan"/> interval string.
        /// </summary>
        public EntityScheduleAccessor<TEntity> Every(
            string cronOrInterval,
            Func<IServiceProvider, CancellationToken, Task> run)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(cronOrInterval);
            ArgumentNullException.ThrowIfNull(run);

            EntityScheduleRegistry.Register(new EntityScheduleEntry(
                Id: Guid.CreateVersion7().ToString("N"),
                EntityType: typeof(TEntity),
                Schedule: cronOrInterval.Trim(),
                ExecuteAsync: run));

            return this;
        }

        /// <summary>
        /// Schedules a scoped <paramref name="run"/> callback on the specified <see cref="TimeSpan"/> interval.
        /// </summary>
        public EntityScheduleAccessor<TEntity> Every(
            TimeSpan interval,
            Func<IServiceProvider, CancellationToken, Task> run)
        {
            if (interval <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(interval), "Schedule interval must be positive.");
            return Every(interval.ToString("c", CultureInfo.InvariantCulture), run);
        }

        /// <summary>
        /// Schedules <paramref name="run"/> on the specified cron expression or <see cref="TimeSpan"/> interval string.
        /// </summary>
        public EntityScheduleAccessor<TEntity> Every(
            string cronOrInterval,
            Func<CancellationToken, Task> run)
        {
            ArgumentNullException.ThrowIfNull(run);
            return Every(cronOrInterval, (_, ct) => run(ct));
        }

        /// <summary>
        /// Schedules <paramref name="run"/> on the specified <see cref="TimeSpan"/> interval.
        /// </summary>
        public EntityScheduleAccessor<TEntity> Every(
            TimeSpan interval,
            Func<CancellationToken, Task> run)
        {
            ArgumentNullException.ThrowIfNull(run);
            return Every(interval, (_, ct) => run(ct));
        }

        /// <summary>Removes every <c>Entity.Schedule</c> registration for <typeparamref name="TEntity"/>.</summary>
        public EntityScheduleAccessor<TEntity> ResetSchedules()
        {
            EntityScheduleRegistry.Reset<TEntity>();
            return this;
        }
    }
}

namespace Koan.Data.Core.Model
{
    /// <summary>Delivers <c>TEntity.Schedule</c> on every <see cref="IEntity"/> when <c>Koan.Jobs</c> is referenced.</summary>
    public static class EntityScheduleExtensions
    {
        extension<TEntity>(TEntity) where TEntity : class, IEntity
        {
            public static Koan.Jobs.EntityScheduleAccessor<TEntity> Schedule => default;
        }
    }
}
