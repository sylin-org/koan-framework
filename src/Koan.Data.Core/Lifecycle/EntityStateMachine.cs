using System.Linq.Expressions;
using System.Reflection;
using System.Security.Claims;
using Koan.Core.Hosting.App;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Infrastructure;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Lifecycle;

/// <summary>Well-known context item keys used during state-machine transition dispatch.</summary>
public static class EntityStateMachineContextKeys
{
    public const string InvokedTransitionKey = "koan:data:lifecycle:invoked-transition";
}

public sealed record EntityTransitionInfo(
    string Verb,
    string StatePropertyName,
    Type StateType,
    IReadOnlyList<object?> FromStates,
    object? ToState,
    string? Access,
    bool HasGuard,
    string? GuardMessage,
    bool HasStamp);

public interface IEntityStateMachineMetadata
{
    Type EntityType { get; }
    string StatePropertyName { get; }
    Type StateType { get; }
    IReadOnlyList<object?> InitialStates { get; }
    IReadOnlyList<EntityTransitionInfo> Transitions { get; }
    object? ReadStateBoxed(object entity);
    void WriteStateBoxed(object entity, object? state);
    EntityTransitionInfo? MatchTransition(string verb, object? fromState);
    bool EvaluateGuardBoxed(string verb, object? fromState, object entity, out string? guardMessage);
    void ApplyStampBoxed(string verb, object? fromState, object entity);
    IDisposable EnterTransitionDispatch(string verb);
}

public interface IEntityStateMachineCatalog
{
    Type EntityType { get; }
    IReadOnlyList<IEntityStateMachineMetadata> StateMachines { get; }
}

/// <summary>Fluent builder for declaring one typed state machine on an entity property.</summary>
public sealed class EntityStateMachineBuilder<TEntity, TState>
    where TEntity : class
{
    private readonly EntityLifecyclePlan<TEntity> _plan;
    private readonly EntityStateMachineMetadata<TEntity, TState> _metadata;

    internal EntityStateMachineBuilder(
        EntityLifecyclePlan<TEntity> plan,
        EntityStateMachineMetadata<TEntity, TState> metadata)
    {
        _plan = plan;
        _metadata = metadata;
    }

    /// <summary>Restricts the initial state(s) allowed when inserting or first saving <typeparamref name="TEntity"/>.</summary>
    public EntityStateMachineBuilder<TEntity, TState> Initial(params TState[] allowedInitialStates)
    {
        ArgumentNullException.ThrowIfNull(allowedInitialStates);
        if (allowedInitialStates.Length == 0)
            throw new ArgumentException("Specify at least one allowed initial state.", nameof(allowedInitialStates));

        _plan.EnsureMutable();
        _metadata.SetInitialStates(allowedInitialStates);
        return this;
    }

    /// <summary>Configures how state values are formatted in transition refusal sentences.</summary>
    public EntityStateMachineBuilder<TEntity, TState> Word(Func<TState, string> word)
    {
        ArgumentNullException.ThrowIfNull(word);
        _plan.EnsureMutable();
        _metadata.SetWord(word);
        return this;
    }

    /// <summary>Declares a named transition rule from a single source state.</summary>
    public EntityTransitionRuleBuilder<TEntity, TState> On(
        string verb,
        TState from,
        TState to,
        string? access = null,
        Func<TEntity, bool>? guard = null,
        string? guardMessage = null,
        Action<TEntity>? stamp = null)
        => On(verb, [from], to, access, guard, guardMessage, stamp);

    /// <summary>Declares a named transition rule from one or more source states.</summary>
    public EntityTransitionRuleBuilder<TEntity, TState> On(
        string verb,
        IReadOnlyList<TState> from,
        TState to,
        string? access = null,
        Func<TEntity, bool>? guard = null,
        string? guardMessage = null,
        Action<TEntity>? stamp = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        ArgumentNullException.ThrowIfNull(from);
        if (from.Count == 0)
            throw new ArgumentException("Specify at least one source state for the transition.", nameof(from));

        _plan.EnsureMutable();
        var rule = _metadata.AddRule(verb, from, to, access, guard, guardMessage, stamp);
        return new EntityTransitionRuleBuilder<TEntity, TState>(this, _plan, rule);
    }
}

/// <summary>Fluent builder for post-transition actions attached to a single transition rule.</summary>
public sealed class EntityTransitionRuleBuilder<TEntity, TState>
    where TEntity : class
{
    private readonly EntityStateMachineBuilder<TEntity, TState> _parent;
    private readonly EntityLifecyclePlan<TEntity> _plan;
    private readonly EntityStateMachineMetadata<TEntity, TState>.TransitionRule _rule;

    internal EntityTransitionRuleBuilder(
        EntityStateMachineBuilder<TEntity, TState> parent,
        EntityLifecyclePlan<TEntity> plan,
        EntityStateMachineMetadata<TEntity, TState>.TransitionRule rule)
    {
        _parent = parent;
        _plan = plan;
        _rule = rule;
    }

    /// <summary>Registers an asynchronous handler invoked in <c>AfterUpsert</c> only when this transition rule matched.</summary>
    public EntityTransitionRuleBuilder<TEntity, TState> AfterTransition(
        Func<EntityLifecycleContext<TEntity>, ValueTask> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _plan.EnsureMutable();
        _rule.AfterHandlers.Add(handler);
        return this;
    }

    /// <summary>Registers a synchronous handler invoked in <c>AfterUpsert</c> only when this transition rule matched.</summary>
    public EntityTransitionRuleBuilder<TEntity, TState> AfterTransition(
        Action<EntityLifecycleContext<TEntity>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AfterTransition(ctx =>
        {
            handler(ctx);
            return ValueTask.CompletedTask;
        });
    }

    /// <summary>Forwards to declare another transition rule on the parent state machine.</summary>
    public EntityTransitionRuleBuilder<TEntity, TState> On(
        string verb,
        TState from,
        TState to,
        string? access = null,
        Func<TEntity, bool>? guard = null,
        string? guardMessage = null,
        Action<TEntity>? stamp = null)
        => _parent.On(verb, from, to, access, guard, guardMessage, stamp);

    /// <summary>Forwards to declare another transition rule on the parent state machine.</summary>
    public EntityTransitionRuleBuilder<TEntity, TState> On(
        string verb,
        IReadOnlyList<TState> from,
        TState to,
        string? access = null,
        Func<TEntity, bool>? guard = null,
        string? guardMessage = null,
        Action<TEntity>? stamp = null)
        => _parent.On(verb, from, to, access, guard, guardMessage, stamp);
}

internal interface IFreezableStateMachine : IEntityStateMachineMetadata
{
    void Freeze();
    string DescribeInvalidTransition(string verb, object? fromState);
}

internal sealed class EntityStateMachineMetadata<TEntity, TState> : IFreezableStateMachine
    where TEntity : class
{
    private readonly Func<TEntity, TState> _getter;
    private readonly Action<TEntity, TState> _setter;
    private readonly string _matchedRuleKey;
    private readonly object _gate = new();
    private List<TState> _initialStates = [];
    private List<TransitionRule> _rules = [];
    private Func<TState, string> _word = static value => $"{value}";
    private IReadOnlyList<object?> _frozenInitialStates = [];
    private IReadOnlyList<EntityTransitionInfo> _frozenTransitions = [];
    private bool _frozen;

    internal sealed class TransitionRule
    {
        public required string Verb { get; init; }
        public required IReadOnlyList<TState> FromStates { get; init; }
        public required TState ToState { get; init; }
        public required string? Access { get; init; }
        public required Func<TEntity, bool>? Guard { get; init; }
        public required string? GuardMessage { get; init; }
        public required Action<TEntity>? Stamp { get; init; }
        public required EntityTransitionInfo Info { get; init; }
        public List<Func<EntityLifecycleContext<TEntity>, ValueTask>> AfterHandlers { get; } = [];
    }

    public EntityStateMachineMetadata(
        string statePropertyName,
        Func<TEntity, TState> getter,
        Action<TEntity, TState> setter)
    {
        StatePropertyName = statePropertyName;
        _getter = getter;
        _setter = setter;
        _matchedRuleKey = $"koan:data:lifecycle:sm:{typeof(TEntity).FullName}:{statePropertyName}";
    }

    public Type EntityType => typeof(TEntity);
    public string StatePropertyName { get; }
    public Type StateType => typeof(TState);

    public IReadOnlyList<object?> InitialStates
    {
        get
        {
            Freeze();
            return _frozenInitialStates;
        }
    }

    public IReadOnlyList<EntityTransitionInfo> Transitions
    {
        get
        {
            Freeze();
            return _frozenTransitions;
        }
    }

    internal void SetInitialStates(TState[] initialStates)
    {
        lock (_gate)
        {
            _initialStates = [.. initialStates];
        }
    }

    internal void SetWord(Func<TState, string> word)
    {
        lock (_gate)
        {
            _word = word;
        }
    }

    internal TransitionRule AddRule(
        string verb,
        IReadOnlyList<TState> from,
        TState to,
        string? access,
        Func<TEntity, bool>? guard,
        string? guardMessage,
        Action<TEntity>? stamp)
    {
        var normalizedVerb = verb.Trim();
        var normalizedAccess = string.IsNullOrWhiteSpace(access) ? null : access.Trim();
        var fromSnapshot = from.ToArray();

        lock (_gate)
        {
            // A frozen machine belongs to an active host: a plan merged from it (a lifecycle contributor's) shares this
            // machine, so a rule added there would change the host's machine under it.
            if (_frozen)
                throw new InvalidOperationException(
                    $"{typeof(TEntity).Name}.{StatePropertyName} is already active and can no longer be changed. " +
                    "Declare its transitions while the host is being composed.");

            foreach (var existing in _rules)
            {
                if (!string.Equals(existing.Verb, normalizedVerb, StringComparison.OrdinalIgnoreCase))
                    continue;

                foreach (var candidateFrom in fromSnapshot)
                {
                    if (existing.FromStates.Any(f => EqualityComparer<TState>.Default.Equals(f, candidateFrom)))
                    {
                        throw new InvalidOperationException(
                            $"Transition '{normalizedVerb}' from '{Worded(candidateFrom)}' on {typeof(TEntity).Name}.{StatePropertyName} is already declared.");
                    }
                }
            }

            var info = new EntityTransitionInfo(
                Verb: normalizedVerb,
                StatePropertyName: StatePropertyName,
                StateType: typeof(TState),
                FromStates: fromSnapshot.Select(static s => (object?)s).ToArray(),
                ToState: to,
                Access: normalizedAccess,
                HasGuard: guard is not null,
                GuardMessage: guardMessage,
                HasStamp: stamp is not null);

            var rule = new TransitionRule
            {
                Verb = normalizedVerb,
                FromStates = fromSnapshot,
                ToState = to,
                Access = normalizedAccess,
                Guard = guard,
                GuardMessage = guardMessage,
                Stamp = stamp,
                Info = info,
            };

            _rules.Add(rule);
            return rule;
        }
    }

    public void Freeze()
    {
        if (_frozen) return;
        lock (_gate)
        {
            if (_frozen) return;

            _initialStates = [.. _initialStates];
            _rules = [.. _rules];
            _frozenInitialStates = _initialStates.Select(static s => (object?)s).ToArray();
            _frozenTransitions = _rules.Select(static r => r.Info).ToArray();
            _frozen = true;
        }
    }

    public object? ReadStateBoxed(object entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return _getter((TEntity)entity);
    }

    public void WriteStateBoxed(object entity, object? state)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (state is null)
        {
            if (default(TState) is null)
            {
                _setter((TEntity)entity, default!);
                return;
            }

            throw new ArgumentNullException(nameof(state), $"State property '{typeof(TEntity).Name}.{StatePropertyName}' is non-nullable.");
        }

        _setter((TEntity)entity, UnboxState(state));
    }

    public EntityTransitionInfo? MatchTransition(string verb, object? fromState)
    {
        if (string.IsNullOrWhiteSpace(verb)) return null;
        if (!TryUnboxState(fromState, out var typedFrom)) return null;
        return FindRule(verb, typedFrom)?.Info;
    }

    public bool EvaluateGuardBoxed(string verb, object? fromState, object entity, out string? guardMessage)
    {
        ArgumentNullException.ThrowIfNull(entity);
        guardMessage = null;
        if (string.IsNullOrWhiteSpace(verb) || !TryUnboxState(fromState, out var typedFrom))
            return false;

        var rule = FindRule(verb, typedFrom);
        if (rule is null) return false;
        if (rule.Guard is null) return true;

        var allowed = rule.Guard((TEntity)entity);
        if (!allowed) guardMessage = rule.GuardMessage;
        return allowed;
    }

    public void ApplyStampBoxed(string verb, object? fromState, object entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        if (string.IsNullOrWhiteSpace(verb) || !TryUnboxState(fromState, out var typedFrom))
            return;

        FindRule(verb, typedFrom)?.Stamp?.Invoke((TEntity)entity);
    }

    public IDisposable EnterTransitionDispatch(string verb)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        return EntityLifecyclePlan<TEntity>.EnterTransitionDispatch(verb);
    }

    public string DescribeInvalidTransition(string verb, object? fromState)
    {
        var typedFrom = TryUnboxState(fromState, out var s) ? s : default!;
        var allowed = _rules
            .Where(r => r.FromStates.Any(f => EqualityComparer<TState>.Default.Equals(f, typedFrom)))
            .Select(static r => r.Verb)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return allowed.Length == 0
            ? $"Transition '{verb}' cannot run on {typeof(TEntity).Name} from {StatePropertyName} = {Worded(typedFrom)}; no transitions leave {Worded(typedFrom)}."
            : $"Transition '{verb}' cannot run on {typeof(TEntity).Name} from {StatePropertyName} = {Worded(typedFrom)}; allowed from {Worded(typedFrom)}: {string.Join(", ", allowed)}.";
    }

    internal ValueTask<EntityLifecycleResult> ValidateBeforeUpsert(EntityLifecycleContext<TEntity> context)
    {
        Freeze();
        var currentState = _getter(context.Current);

        if (context.Prior is null)
        {
            if (_initialStates.Count > 0 && !_initialStates.Any(s => EqualityComparer<TState>.Default.Equals(s, currentState)))
            {
                throw new Refusal(Reason.Conflict(
                    Constants.Lifecycle.Transition,
                    $"{StatePropertyName} cannot start at {Worded(currentState)}; expected {string.Join(" or ", _initialStates.Select(Worded))}."));
            }

            return ValueTask.FromResult(context.Proceed());
        }

        var priorState = _getter(context.Prior);

        if (context.Items.TryGetValue(EntityStateMachineContextKeys.InvokedTransitionKey, out var rawVerb)
            && rawVerb is string invokedVerb
            && HasVerb(invokedVerb))
        {
            var rule = FindRule(invokedVerb, priorState);
            if (rule is null || !EqualityComparer<TState>.Default.Equals(rule.ToState, currentState))
            {
                throw new Refusal(Reason.Conflict(
                    Constants.Lifecycle.Transition,
                    rule is null
                        ? DescribeInvalidTransition(invokedVerb, priorState)
                        : $"{StatePropertyName} cannot go from {Worded(priorState)} to {Worded(currentState)} via '{invokedVerb}'."));
            }

            if (rule.Guard is not null && !rule.Guard(context.Current))
            {
                throw new Refusal(Reason.Conflict(
                    Constants.Lifecycle.Transition,
                    rule.GuardMessage ?? $"Transition '{rule.Verb}' on {typeof(TEntity).Name} was refused by its guard."));
            }

            context.Items[_matchedRuleKey] = rule;
            return ValueTask.FromResult(context.Proceed());
        }

        if (EqualityComparer<TState>.Default.Equals(priorState, currentState))
        {
            return ValueTask.FromResult(context.Proceed());
        }

        var matching = _rules
            .Where(r => r.FromStates.Any(f => EqualityComparer<TState>.Default.Equals(f, priorState))
                        && EqualityComparer<TState>.Default.Equals(r.ToState, currentState))
            .ToArray();

        if (matching.Length == 0)
        {
            var next = _rules
                .Where(r => r.FromStates.Any(f => EqualityComparer<TState>.Default.Equals(f, priorState)))
                .Select(r => Worded(r.ToState))
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            throw new Refusal(Reason.Conflict(
                Constants.Lifecycle.Transition,
                $"{StatePropertyName} does not go from {Worded(priorState)} to {Worded(currentState)}; " +
                (next.Length == 0
                    ? $"nothing follows {Worded(priorState)}."
                    : $"from {Worded(priorState)} it goes to {string.Join(" or ", next)}.")));
        }

        var passing = matching.FirstOrDefault(r => r.Guard is null || r.Guard(context.Current));
        if (passing is null)
        {
            var message = matching.Select(static r => r.GuardMessage).FirstOrDefault(static m => !string.IsNullOrWhiteSpace(m))
                ?? $"Transition from {Worded(priorState)} to {Worded(currentState)} on {typeof(TEntity).Name} was refused by its guard.";
            throw new Refusal(Reason.Conflict(Constants.Lifecycle.Transition, message));
        }

        context.Items[_matchedRuleKey] = passing;
        return ValueTask.FromResult(context.Proceed());
    }

    internal async ValueTask RunAfterUpsert(EntityLifecycleContext<TEntity> context)
    {
        Freeze();

        TransitionRule? matched = null;
        if (context.Items.TryGetValue(_matchedRuleKey, out var obj) && obj is TransitionRule recorded)
        {
            matched = recorded;
        }
        else if (context.Prior is not null)
        {
            var priorState = _getter(context.Prior);
            var currentState = _getter(context.Current);

            if (context.Items.TryGetValue(EntityStateMachineContextKeys.InvokedTransitionKey, out var rawVerb)
                && rawVerb is string invokedVerb
                && HasVerb(invokedVerb))
            {
                var candidate = FindRule(invokedVerb, priorState);
                if (candidate is not null && EqualityComparer<TState>.Default.Equals(candidate.ToState, currentState))
                    matched = candidate;
            }
            else if (!EqualityComparer<TState>.Default.Equals(priorState, currentState))
            {
                matched = _rules.FirstOrDefault(r =>
                    r.FromStates.Any(f => EqualityComparer<TState>.Default.Equals(f, priorState))
                    && EqualityComparer<TState>.Default.Equals(r.ToState, currentState)
                    && (r.Guard is null || r.Guard(context.Current)));
            }
        }

        if (matched is null || matched.AfterHandlers.Count == 0) return;

        foreach (var handler in matched.AfterHandlers)
        {
            await handler(context).ConfigureAwait(false);
        }
    }

    private bool HasVerb(string verb)
        => _rules.Any(r => string.Equals(r.Verb, verb, StringComparison.OrdinalIgnoreCase));

    private TransitionRule? FindRule(string verb, TState from)
        => _rules.FirstOrDefault(r =>
            string.Equals(r.Verb, verb, StringComparison.OrdinalIgnoreCase)
            && r.FromStates.Any(f => EqualityComparer<TState>.Default.Equals(f, from)));

    private string Worded(TState value) => value is null ? "none" : _word(value);

    private TState UnboxState(object state)
    {
        if (TryUnboxState(state, out var typed))
            return typed;

        throw new ArgumentException(
            $"Value '{state}' of type '{state.GetType().FullName}' cannot be converted to '{typeof(TState).FullName}'.",
            nameof(state));
    }

    private static bool TryUnboxState(object? state, out TState value)
    {
        if (state is null)
        {
            if (default(TState) is null)
            {
                value = default!;
                return true;
            }

            value = default!;
            return false;
        }

        if (state is TState typed)
        {
            value = typed;
            return true;
        }

        var targetType = Nullable.GetUnderlyingType(typeof(TState)) ?? typeof(TState);
        if (targetType.IsEnum)
        {
            if (state is string text && Enum.TryParse(targetType, text, ignoreCase: true, out var parsed) && parsed is not null)
            {
                value = (TState)parsed;
                return true;
            }

            if (state is IConvertible)
            {
                try
                {
                    var converted = Enum.ToObject(targetType, state);
                    value = (TState)converted;
                    return true;
                }
                catch
                {
                    // fall through
                }
            }
        }

        value = default!;
        return false;
    }

    internal static (string PropertyName, Func<TEntity, TState> Getter, Action<TEntity, TState> Setter) CompileAccessors(
        Expression<Func<TEntity, TState>> member)
    {
        ArgumentNullException.ThrowIfNull(member);
        var body = member.Body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Operand: var operand }
            ? operand
            : member.Body;

        if (body is not MemberExpression { Member: PropertyInfo prop })
            throw new ArgumentException(
                $"Name the writable state property of {typeof(TEntity).Name}, as entity => entity.Status.",
                nameof(member));

        if (!prop.CanRead || prop.GetSetMethod(nonPublic: true) is not { } setterMethod)
            throw new ArgumentException(
                $"State property '{typeof(TEntity).Name}.{prop.Name}' must have both a getter and a setter.",
                nameof(member));

        var param = Expression.Parameter(typeof(TEntity), "entity");
        var getterExpr = Expression.Lambda<Func<TEntity, TState>>(Expression.Property(param, prop), param);

        var valueParam = Expression.Parameter(typeof(TState), "value");
        var setterExpr = Expression.Lambda<Action<TEntity, TState>>(
            Expression.Call(param, setterMethod, valueParam), param, valueParam);

        return (prop.Name, getterExpr.Compile(), setterExpr.Compile());
    }
}

internal static class EntityStateMachineLookup
{
    public static IEntityStateMachineCatalog? TryGetCatalog<TEntity>()
        where TEntity : class
        => TryGetCatalog<TEntity>(out _);

    /// <summary>The bound host's catalog for <typeparamref name="TEntity"/>, with the host that declared it.</summary>
    public static IEntityStateMachineCatalog? TryGetCatalog<TEntity>(out IServiceProvider? host)
        where TEntity : class
    {
        var services = host = AppHost.Current;
        if (services is null) return null;

        if (services.GetService(typeof(EntityLifecyclePlan<TEntity>)) is IEntityStateMachineCatalog direct)
            return direct;

        if (services.GetService(typeof(IEnumerable<IEntityStateMachineCatalog>)) is IEnumerable<IEntityStateMachineCatalog> catalogs)
        {
            foreach (var catalog in catalogs)
            {
                if (catalog.EntityType == typeof(TEntity))
                    return catalog;
            }
        }

        return null;
    }

    public static (IEntityStateMachineCatalog Catalog, IServiceProvider Host) RequireCatalog<TEntity>()
        where TEntity : class
        => TryGetCatalog<TEntity>(out var host) is { } catalog && host is not null
            ? (catalog, host)
            : throw new InvalidOperationException(
                $"No state machine is declared for '{typeof(TEntity).Name}'. Declare one via {typeof(TEntity).Name}.Lifecycle.States(...).");

    public static (IEntityStateMachineMetadata Machine, EntityTransitionInfo Info, object? FromState) ResolveTransition<TEntity>(
        IEntityStateMachineCatalog catalog,
        string verb,
        TEntity entity)
        where TEntity : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        ArgumentNullException.ThrowIfNull(entity);
        var trimmedVerb = verb.Trim();

        IEntityStateMachineMetadata? verbOwner = null;
        object? ownerFromState = null;

        foreach (var machine in catalog.StateMachines)
        {
            if (!machine.Transitions.Any(t => string.Equals(t.Verb, trimmedVerb, StringComparison.OrdinalIgnoreCase)))
                continue;

            var currentState = machine.ReadStateBoxed(entity);
            if (machine.MatchTransition(trimmedVerb, currentState) is { } matched)
            {
                return (machine, matched, currentState);
            }

            verbOwner ??= machine;
            ownerFromState ??= currentState;
        }

        if (verbOwner is not null)
        {
            var message = verbOwner is IFreezableStateMachine freezable
                ? freezable.DescribeInvalidTransition(trimmedVerb, ownerFromState)
                : $"Transition '{trimmedVerb}' cannot run on {typeof(TEntity).Name} from '{ownerFromState}'.";
            throw new Refusal(Reason.Conflict(Constants.Lifecycle.Transition, message));
        }

        throw new Refusal(Reason.Conflict(
            Constants.Lifecycle.Transition,
            $"Unknown transition '{trimmedVerb}' on {typeof(TEntity).Name}."));
    }

    /// <summary>
    /// Gates a transition run with <paramref name="user"/> on <paramref name="entity"/> through the access evaluator of
    /// <paramref name="host"/>, the host whose catalog declared it: the same decision the host's HTTP and MCP surfaces
    /// give (O17). A host with no evaluator gates nothing; it warned once at start when a transition declares access (O14).
    /// </summary>
    public static async ValueTask CheckAccess<TEntity>(IServiceProvider host, TEntity entity, EntityTransitionInfo info,
        ClaimsPrincipal? user, CancellationToken ct)
        where TEntity : class
    {
        if (user is null)
            return;

        if (host.GetService(typeof(IEntityTransitionAccessEvaluator)) is IEntityTransitionAccessEvaluator evaluator
            && await evaluator.Decide(entity, info, user, ct).ConfigureAwait(false) is { } refused)
        {
            throw new Refusal(refused);
        }
    }
}
