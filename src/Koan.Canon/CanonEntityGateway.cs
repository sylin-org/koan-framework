using System;
using System.Collections.Concurrent;
using Koan.Core.Composition;

namespace Koan.Canon;

/// <summary>
/// Type-scoped canon surface for a <see cref="CanonEntity"/>: reached as <c>Person.Canon</c>. A stateless facade:
/// the rules and observers it declares join the canon catalog of the host being composed - the external complement
/// to the model's own <see cref="CanonEntity.OnIntake"/> override. Rules run after the model's override, in
/// declaration order, before user Validation contributors.
/// </summary>
/// <remarks>
/// Declare while the host composes: inside <c>AddKoan(() =&gt; ...)</c>, an <c>IConfiguredEntity.Configure</c>
/// method, or a module registration. A declaration made while no host composes refuses with a corrective. The
/// <see cref="Hold"/> surface reads the running host and needs no composition.
/// </remarks>
public readonly struct CanonEntityGateway<TModel>
    where TModel : CanonEntity, new()
{
    /// <summary>
    /// Register a business rule. Runs at the business checkpoint (first occupant of Distribution,
    /// after the synthetic candidate is complete): return null to pass, or a justification string
    /// to hold the receipt as Refused. Rules run in registration order; first hold wins.
    /// </summary>
    public CanonEntityGateway<TModel> OnRule(Func<TModel, string?> rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        Declare(nameof(OnRule)).AddRule(candidate => Task.FromResult(rule(candidate)));
        return this;
    }

    /// <summary>Async business rule — same name, async by nature (a CRM lookup lives here).</summary>
    public CanonEntityGateway<TModel> OnRule(Func<TModel, Task<string?>> rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        Declare(nameof(OnRule)).AddRule(rule);
        return this;
    }

    /// <summary>
    /// Register an arrival-normalization rule. Mutate the candidate in place and return it;
    /// returning null, or a different instance, fails the operation correctively - exactly like
    /// the model's own override.
    /// </summary>
    public CanonEntityGateway<TModel> OnIntake(Func<TModel, TModel> rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        Declare(nameof(OnIntake)).AddIntake(rule);
        return this;
    }

    /// <summary>
    /// Mutation-style overload for rules that adjust fields and return nothing.
    /// </summary>
    public CanonEntityGateway<TModel> OnIntake(Action<TModel> rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        Declare(nameof(OnIntake)).AddIntake(candidate =>
        {
            rule(candidate);
            return candidate;
        });
        return this;
    }

    /// <summary>Observes canonized arrivals: the canonical record and indexes are durable.</summary>
    public CanonEntityGateway<TModel> OnCommitted(Action<CanonizationResult<TModel>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Declare(nameof(OnCommitted)).AddObserver(CanonizationOutcome.Canonized, handler);
        return this;
    }

    /// <summary>Observes parked operations: the payload waits as a staged receipt.</summary>
    public CanonEntityGateway<TModel> OnParked(Action<CanonizationResult<TModel>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Declare(nameof(OnParked)).AddObserver(CanonizationOutcome.Parked, handler);
        return this;
    }

    /// <summary>Observes failed operations: nothing was committed.</summary>
    public CanonEntityGateway<TModel> OnFailed(Action<CanonizationResult<TModel>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        Declare(nameof(OnFailed)).AddObserver(CanonizationOutcome.Failed, handler);
        return this;
    }

    /// <summary>
    /// The hold surface: scoreboard (`Counts`), triage (query the stage receipts directly), and
    /// the `Recover` verb. See `canon-rides-jobs.md` and the canon language document.
    /// </summary>
    public HoldGateway<TModel> Hold => new();

    private static CanonRulePlan<TModel> Declare(string verb)
        => KoanCompositionScope.Declare($"{typeof(TModel).Name}.Canon.{verb}", CanonGatewayCatalog.Create)
            .Plan<TModel>();
}

/// <summary>
/// The canon rules and observers one host declared for <typeparamref name="TModel"/>. Declared while the host
/// composes; read by the runtime that host built.
/// </summary>
internal sealed class CanonRulePlan<TModel>
    where TModel : CanonEntity, new()
{
    private readonly object _gate = new();
    private readonly List<Func<TModel, TModel>> _intakeRules = [];
    private readonly List<Func<TModel, Task<string?>>> _businessRules = [];
    private readonly List<Action<CanonizationResult<TModel>>> _committedHandlers = [];
    private readonly List<Action<CanonizationResult<TModel>>> _parkedHandlers = [];
    private readonly List<Action<CanonizationResult<TModel>>> _failedHandlers = [];

    internal void AddRule(Func<TModel, Task<string?>> rule)
    {
        lock (_gate) _businessRules.Add(rule);
    }

    internal void AddIntake(Func<TModel, TModel> rule)
    {
        lock (_gate) _intakeRules.Add(rule);
    }

    internal void AddObserver(CanonizationOutcome outcome, Action<CanonizationResult<TModel>> handler)
    {
        lock (_gate)
        {
            var handlers = outcome switch
            {
                CanonizationOutcome.Canonized => _committedHandlers,
                CanonizationOutcome.Parked => _parkedHandlers,
                CanonizationOutcome.Failed => _failedHandlers,
                _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Canon observes Canonized, Parked and Failed outcomes.")
            };
            handlers.Add(handler);
        }
    }

    internal IReadOnlyList<Func<TModel, Task<string?>>> RuleSnapshot()
    {
        lock (_gate)
        {
            return [.. _businessRules];
        }
    }

    internal TModel ApplyIntakeRules(TModel candidate)
    {
        Func<TModel, TModel>[] rules;
        lock (_gate)
        {
            rules = [.. _intakeRules];
        }

        foreach (var rule in rules)
        {
            var applied = rule(candidate)
                ?? throw new InvalidOperationException(
                    $"A canon intake rule for '{typeof(TModel).Name}' returned null. " +
                    "Return the candidate (transformed or not); rejection belongs to a Validation contributor emitting a Failed event.");

            if (!ReferenceEquals(applied, candidate))
            {
                throw new InvalidOperationException(
                    $"A canon intake rule for '{typeof(TModel).Name}' returned a different instance. " +
                    "Mutate the candidate in place and return it - the pipeline carries one arriving instance through its phases.");
            }
        }

        return candidate;
    }

    /// <summary>
    /// Invokes the observers registered for <paramref name="result"/>'s outcome. Runs after the
    /// commit checkpoints are done; handler exceptions surface to the caller after the durable
    /// state is already recorded.
    /// </summary>
    internal void RaiseOutcome(CanonizationResult<TModel> result)
    {
        ArgumentNullException.ThrowIfNull(result);

        Action<CanonizationResult<TModel>>[] handlers;
        lock (_gate)
        {
            handlers = result.Outcome switch
            {
                CanonizationOutcome.Canonized => [.. _committedHandlers],
                CanonizationOutcome.Parked => [.. _parkedHandlers],
                CanonizationOutcome.Failed => [.. _failedHandlers],
                _ => []
            };
        }

        foreach (var handler in handlers)
        {
            handler(result);
        }
    }
}

/// <summary>
/// One host's canon rule plans, keyed by model type. Attached by the canon module and declared into through
/// <see cref="CanonEntityGateway{TModel}"/> while the host composes; the host's runtime receives it once.
/// </summary>
internal sealed class CanonGatewayCatalog
{
    private readonly ConcurrentDictionary<Type, object> _plans = new();

    internal static CanonGatewayCatalog Create() => new();

    /// <summary>The plan for <typeparamref name="TModel"/>, created on first declaration.</summary>
    public CanonRulePlan<TModel> Plan<TModel>()
        where TModel : CanonEntity, new()
        => (CanonRulePlan<TModel>)_plans.GetOrAdd(typeof(TModel), static _ => new CanonRulePlan<TModel>());

    /// <summary>The plan for <typeparamref name="TModel"/>, or <see langword="null"/> when nothing was declared for it.</summary>
    public CanonRulePlan<TModel>? Find<TModel>()
        where TModel : CanonEntity, new()
        => _plans.TryGetValue(typeof(TModel), out var plan) ? (CanonRulePlan<TModel>)plan : null;
}
