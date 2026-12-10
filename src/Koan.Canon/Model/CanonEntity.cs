using System;
using System.Threading;
using System.Threading.Tasks;
using Koan.Canon;
using Koan.Core.Hosting.App;
using Koan.Data.Core.Model;

namespace Koan.Canon
{
    /// <summary>
    /// Base type for canonical aggregates. Extends the Koan entity base while tracking canon metadata and state.
    /// </summary>
    public abstract class CanonEntity : Entity, ICanonModel
    {
        private CanonMetadata _metadata = new();
        private CanonState _state = CanonState.Default;

        /// <summary>
        /// Canon metadata describing sources, policies, and lineage for this entity. The runtime establishes it, so it is
        /// server-owned on the wire (SEC-0044): an intake body that names it is refused.
        /// </summary>
        [Koan.Data.Abstractions.Annotations.ServerOwned]
        public CanonMetadata Metadata
        {
            get => _metadata;
            set
            {
                _metadata = value ?? new CanonMetadata();
                _state = _metadata.State.Copy();
            }
        }

        /// <summary>
        /// Current canon state combining lifecycle, readiness, and consumer signals.
        /// </summary>
        /// <remarks>
        /// The private setter is also how a load restores the stored state (the Entity document contract restores
        /// non-public setters), so it only aligns the metadata: restoring is not canonization activity and must not
        /// re-stamp <see cref="CanonMetadata.CanonizedAt"/>, or no two loads of one row fingerprint alike and
        /// <c>Data.Move</c> never deletes the source row (dogfood #23). <see cref="SetState"/> and
        /// <see cref="ApplyState"/>, the state changes, stamp it.
        /// </remarks>
        public CanonState State
        {
            get => _state;
            private set
            {
                _state = value ?? CanonState.Default;
                _metadata.State = _state.Copy();
            }
        }

        /// <summary>
        /// Sets the canon state. Prefer helper methods such as <see cref="ApplyState"/> for incremental updates.
        /// </summary>
        /// <param name="state">State to apply.</param>
        public void SetState(CanonState state)
        {
            State = state ?? CanonState.Default;
            _metadata.Touch();
        }

        /// <summary>
        /// Applies a transformation to the current state.
        /// </summary>
        /// <param name="transform">Transformation delegate.</param>
        public void ApplyState(Func<CanonState, CanonState> transform)
        {
            if (transform is null)
            {
                throw new ArgumentNullException(nameof(transform));
            }

            State = transform(State);
            _metadata.Touch();
        }

        /// <summary>
        /// Ensures metadata remains aligned with the canonical identifier.
        /// </summary>
        public override string Id
        {
            get
            {
                var id = base.Id;
                if (!Metadata.HasCanonicalId)
                {
                    Metadata.AssignCanonicalId(id);
                }

                return id;
            }
            set
            {
                base.Id = value;
                Metadata.AssignCanonicalId(value);
            }
        }

        /// <summary>
        /// Marks the entity as superseded by another canonical identifier.
        /// </summary>
        /// <param name="replacementId">Replacement canonical identifier.</param>
        /// <param name="reason">Optional reason for the supersession.</param>
        public void MarkSuperseded(string replacementId, string? reason = null)
        {
            if (string.IsNullOrWhiteSpace(replacementId))
            {
                throw new ArgumentException("Replacement identifier must be provided.", nameof(replacementId));
            }

            ApplyState(static state => state.WithLifecycle(CanonLifecycle.Superseded));
            Metadata.Lineage.MarkSupersededBy(replacementId, reason);
        }

        /// <summary>
        /// Marks the entity as archived.
        /// </summary>
        /// <param name="notes">Optional archival notes.</param>
        public void Archive(string? notes = null)
        {
            ApplyState(static state => state.WithLifecycle(CanonLifecycle.Archived));
            if (!string.IsNullOrWhiteSpace(notes))
            {
                Metadata.SetTag("archive:notes", notes);
            }
        }

        /// <summary>
        /// Restores the entity to an active state, clearing archival notes if present.
        /// </summary>
        public void Restore()
        {
            ApplyState(static state => state.WithLifecycle(CanonLifecycle.Active));
            Metadata.RemoveTag("archive:notes");
        }

        /// <summary>
        /// Flags the entity as withdrawn.
        /// </summary>
        /// <param name="reason">Reason for withdrawal.</param>
        public void Withdraw(string reason)
        {
            if (string.IsNullOrWhiteSpace(reason))
            {
                throw new ArgumentException("Withdrawal reason must be provided.", nameof(reason));
            }

            ApplyState(static state => state.WithLifecycle(CanonLifecycle.Withdrawn));
            Metadata.SetTag("withdrawn:reason", reason);
        }

        /// <summary>
        /// Arrival normalization hook. Runs first in the Validation phase - before user validators,
        /// before identity keys are matched - so overrides may trim, case, fill defaults, or otherwise
        /// prepare the candidate in place and the aggregation keys see clean values.
        /// Runs before any rule registered on <c>TModel.Canon</c>.
        /// </summary>
        public virtual void OnIntake() { }
    }
}

namespace Koan.Data.Core.Model
{
    /// <summary>C# 14 static and instance Canon operations for every <see cref="CanonEntity"/> model.</summary>
    public static class CanonEntityExtensions
    {
        extension<TModel>(TModel model) where TModel : CanonEntity, new()
        {
            /// <summary>
            /// The type-scoped canon surface: composition-time rules, staged payloads, and runtime operations
            /// addressed through the entity type (e.g. <c>Person.Canon.OnIntake(...)</c>). Rules declare into the
            /// host being composed; the hold surface reads the running host.
            /// </summary>
            public static CanonEntityGateway<TModel> Canon => default;

            /// <summary>
            /// Canonizes the current entity using the globally registered <see cref="ICanonRuntime"/>.
            /// </summary>
            /// <param name="origin">Optional origin identifier applied to the canonization request.</param>
            /// <param name="configure">Optional delegate to customize <see cref="CanonizationOptions"/>.</param>
            /// <param name="cancellationToken">Cancellation token for the canonization operation.</param>
            public Task<CanonizationResult<TModel>> Canonize(
                string? origin = null,
                Func<CanonizationOptions, CanonizationOptions>? configure = null,
                CancellationToken cancellationToken = default)
            {
                var runtime = AppHost.GetRequiredService<ICanonRuntime>("entity canonization");

                CanonizationOptions? options = null;

                if (!string.IsNullOrWhiteSpace(origin))
                {
                    options = (options ?? CanonizationOptions.Default).WithOrigin(origin!);
                }

                if (configure is not null)
                {
                    var baseOptions = options ?? CanonizationOptions.Default;
                    var configured = configure(baseOptions.Copy())
                        ?? throw new InvalidOperationException("Canonization options delegate must return an instance.");
                    options = configured;
                }

                return runtime.Canonize(model, options, cancellationToken);
            }
        }
    }
}
