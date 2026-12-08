using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Koan.Data.Core.Model;
using Koan.Data.Core.Selection;
using Koan.Jobs;
using Koan.Jobs.Infrastructure;

namespace Koan.Jobs
{
    /// <summary>Resolves the ambient <see cref="IJobCoordinator"/> for the terse <c>.Job</c>/<c>.Jobs</c> accessors
    /// (which run on POCO work-items with no DI of their own).</summary>
    internal static class JobAmbient
    {
        public static IJobCoordinator Coordinator =>
            AppHost.GetRequiredService<IJobCoordinator>(Constants.Operations.Submit);
    }

    /// <summary>Instance job operations for one work-item: <c>model.Job.Submit(action)</c> / <c>.Cancel()</c> / <c>.Status()</c>.</summary>
    public readonly struct JobOps<T> where T : Entity, IKoanJob<T>
    {
        private readonly T _model;
        internal JobOps(T model) => _model = model;

        /// <summary>Enqueue an action on this work-item (empty action = a single-action job).</summary>
        public Task<JobHandle> Submit(string action = "", CancellationToken ct = default)
            => JobAmbient.Coordinator.Submit(_model, action, null, ct);

        /// <summary>Enqueue an action to become visible after a delay.</summary>
        public Task<JobHandle> Submit(string action, TimeSpan after, CancellationToken ct = default)
            => JobAmbient.Coordinator.Submit(_model, action, after, ct);

        /// <summary>Durably cancel this work-item's active job(s).</summary>
        public Task Cancel(CancellationToken ct = default)
            => JobAmbient.Coordinator.CancelWork(typeof(T).FullName!, _model.Id, ct);

        /// <summary>Latest job status for this work-item.</summary>
        public Task<JobStatus?> Status(CancellationToken ct = default)
            => JobAmbient.Coordinator.Status(typeof(T).FullName!, _model.Id, ct);
    }

    /// <summary>Type-level job subsystem for a work-type: <c>MyModel.Jobs.Trigger(action)</c> /
    /// <c>.Cancel(id)</c> / <c>.Status(id)</c> / <c>.Query(...)</c>.</summary>
    public readonly struct JobStatics<T> where T : Entity, IKoanJob<T>
    {
        /// <summary>Trigger an action at the type level (no instance) — the on-demand twin of a scheduled tick. Runs
        /// against an auto-provisioned singleton; overlap coalesces when the type declares an idempotency key.</summary>
        public Task<JobHandle> Trigger(string action, CancellationToken ct = default)
            => JobAmbient.Coordinator.Trigger(typeof(T).FullName!, action, ct);

        /// <summary>Durably cancel a work-item's active job(s) by id.</summary>
        public Task Cancel(string workId, CancellationToken ct = default)
            => JobAmbient.Coordinator.CancelWork(typeof(T).FullName!, workId, ct);

        /// <summary>Latest job status for a work-item by id.</summary>
        public Task<JobStatus?> Status(string workId, CancellationToken ct = default)
            => JobAmbient.Coordinator.Status(typeof(T).FullName!, workId, ct);

        /// <summary>Query this type's jobs (facade / dashboard), newest first: the <see cref="JobQuery.Page"/> of
        /// <see cref="JobQuery.Size"/> matches the query names (JOBS-0010).</summary>
        public Task<IReadOnlyList<JobRecord>> Query(JobQuery query, CancellationToken ct = default)
            => JobAmbient.Coordinator.Where(query with { WorkType = typeof(T).FullName! }, ct);

        /// <summary>Convenience: this type's newest jobs in a given status — the first page of
        /// <see cref="JobQuery.DefaultSize"/>. Page further with <see cref="Query"/>.</summary>
        public Task<IReadOnlyList<JobRecord>> WithStatus(JobStatus status, CancellationToken ct = default)
            => JobAmbient.Coordinator.Where(new JobQuery(WorkType: typeof(T).FullName!, Status: status), ct);

        /// <summary>Declare a code-first schedule for one of this type's actions — the runtime twin of
        /// <c>[JobAction(Schedule = "…")]</c>. The expression grammar is the attribute's: a <c>TimeSpan</c> string
        /// interval, a cron expression, or <c>@boot</c> / <c>@continuous</c>. Declare it while the host composes
        /// (inside <c>AddKoan(() =&gt; ...)</c>, <c>IConfiguredEntity.Configure</c> or a module registration); the
        /// declaration belongs to that host, and its scheduler runs it alongside attribute-declared schedules.</summary>
        /// <exception cref="InvalidOperationException">No Koan host is composing, or the action already has a different cadence.</exception>
        public JobStatics<T> Schedule(string action, string expression)
        {
            ArgumentNullException.ThrowIfNull(action);   // "" is the default single-action token, same as Submit("")
            ArgumentException.ThrowIfNullOrWhiteSpace(expression);
            KoanCompositionScope.Declare($"{typeof(T).Name}.Jobs.Schedule", static () => new JobScheduleCatalog())
                .Register<T>(action, expression);
            return this;
        }

        /// <summary>Interval convenience for <see cref="Schedule(string, string)"/> — a fixed cadence between fires.</summary>
        public JobStatics<T> Schedule(string action, TimeSpan interval)
            => Schedule(action, interval.ToString());

        // --- lifecycle observers (PMC-056): past-participle hooks, fired after the durable write. Declared while the
        //     host composes, like Schedule; each observer belongs to the host that composed it. ---

        /// <summary>Observe engine claims of this type's jobs.</summary>
        public JobStatics<T> OnClaimed(Action<JobEvent<T>> handler) => Observe(JobEventKind.Claimed, handler);

        /// <summary>Observe successful settlement.</summary>
        public JobStatics<T> OnCompleted(Action<JobEvent<T>> handler) => Observe(JobEventKind.Completed, handler);

        /// <summary>Observe terminal failure (retries exhausted).</summary>
        public JobStatics<T> OnFailed(Action<JobEvent<T>> handler) => Observe(JobEventKind.Failed, handler);

        /// <summary>Observe dead-lettering (carrier/unregistered/perpetual-deferral terminal states).</summary>
        public JobStatics<T> OnDeadLettered(Action<JobEvent<T>> handler) => Observe(JobEventKind.DeadLettered, handler);

        /// <summary>Observe cooperative deferral (reschedule / backoff).</summary>
        public JobStatics<T> OnRescheduled(Action<JobEvent<T>> handler) => Observe(JobEventKind.Rescheduled, handler);

        /// <summary>Observe cancellation.</summary>
        public JobStatics<T> OnCancelled(Action<JobEvent<T>> handler) => Observe(JobEventKind.Cancelled, handler);

        /// <summary>Observe stall-reclaims (lease lapse or confirmed worker death).</summary>
        public JobStatics<T> OnStalled(Action<JobEvent<T>> handler) => Observe(JobEventKind.Stalled, handler);

        /// <summary>Observe abandoned executions (this node lost the claim mid-flight and settled nothing).</summary>
        public JobStatics<T> OnAbandoned(Action<JobEvent<T>> handler) => Observe(JobEventKind.Abandoned, handler);

        private JobStatics<T> Observe(JobEventKind kind, Action<JobEvent<T>> handler)
        {
            ArgumentNullException.ThrowIfNull(handler);
            KoanCompositionScope.Declare($"{typeof(T).Name}.Jobs.On{kind}", static () => new JobEventCatalog())
                .Add(kind, handler);
            return this;
        }
    }
}

namespace Koan.Data.Core.Model
{
    /// <summary>The <c>.Job</c> (instance) / <c>.Jobs</c> (static) accessors and pointwise source <c>Submit</c>, delivered via
    /// C# 14 extension members — no source generator, no <c>partial</c> requirement (JOBS-0005 §12.14).</summary>
    public static class JobAccessorExtensions
    {
        extension<T>(T model) where T : Entity, IKoanJob<T>
        {
            /// <summary>This work-item's job operations.</summary>
            public JobOps<T> Job => new(model);
        }

        extension<T>(T) where T : Entity, IKoanJob<T>
        {
            /// <summary>The job subsystem for this work-type.</summary>
            public static JobStatics<T> Jobs => default;
        }

        extension<T>(IEnumerable<T> models) where T : Entity, IKoanJob<T>
        {
            /// <summary>
            /// Submits one action for every Entity in this finite source and returns a fixed-size ledger-acceptance
            /// summary. Source order and multiplicity are observed; declared idempotency may coalesce an item explicitly.
            /// </summary>
            public Task<JobSubmission> Submit(string action = "", CancellationToken ct = default)
                => JobAmbient.Coordinator.SubmitSource(EntityCardinality.Many(models, ct), action, ct);
        }

        extension<T>(IAsyncEnumerable<T> models) where T : Entity, IKoanJob<T>
        {
            /// <summary>
            /// Submits one action for every Entity yielded by this lazy source with sequential backpressure and a
            /// fixed-size ledger-acceptance summary. Streaming bounds producer memory, not ledger growth; model a
            /// window as the job for very large sources.
            /// </summary>
            public Task<JobSubmission> Submit(string action = "", CancellationToken ct = default)
                => JobAmbient.Coordinator.SubmitSource(EntityCardinality.Stream(models, ct), action, ct);
        }
    }
}
