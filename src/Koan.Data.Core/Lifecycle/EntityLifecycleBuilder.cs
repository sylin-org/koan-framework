using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Core.Composition;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core.Lifecycle;

/// <summary>Host-composed lifecycle declarations for one entity type.</summary>
public sealed class EntityLifecycleBuilder<TEntity>
    where TEntity : class
{
    private readonly EntityLifecyclePlan<TEntity>? _plan;

    internal EntityLifecycleBuilder() { }

    internal EntityLifecycleBuilder(EntityLifecyclePlan<TEntity> plan)
    {
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
    }

    public EntityLifecycleBuilder<TEntity> BeforeLoad(
        Func<EntityLifecycleContext<TEntity>, ValueTask<EntityLifecycleResult>> handler)
    {
        Plan().AddBeforeLoad(handler ?? throw new ArgumentNullException(nameof(handler)));
        return this;
    }

    public EntityLifecycleBuilder<TEntity> BeforeLoad(
        Func<EntityLifecycleContext<TEntity>, EntityLifecycleResult> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return BeforeLoad(ctx => new ValueTask<EntityLifecycleResult>(handler(ctx)));
    }

    public EntityLifecycleBuilder<TEntity> AfterLoad(Func<EntityLifecycleContext<TEntity>, ValueTask> handler)
    {
        Plan().AddAfterLoad(handler ?? throw new ArgumentNullException(nameof(handler)));
        return this;
    }

    public EntityLifecycleBuilder<TEntity> AfterLoad(Action<EntityLifecycleContext<TEntity>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AfterLoad(ctx => { handler(ctx); return ValueTask.CompletedTask; });
    }

    public EntityLifecycleBuilder<TEntity> BeforeUpsert(
        Func<EntityLifecycleContext<TEntity>, ValueTask<EntityLifecycleResult>> handler)
    {
        Plan().AddBeforeUpsert(handler ?? throw new ArgumentNullException(nameof(handler)));
        return this;
    }

    public EntityLifecycleBuilder<TEntity> BeforeUpsert(
        Func<EntityLifecycleContext<TEntity>, EntityLifecycleResult> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return BeforeUpsert(ctx => new ValueTask<EntityLifecycleResult>(handler(ctx)));
    }

    /// <summary>
    /// Declares the transitions <paramref name="member"/> takes, each a value it goes from and the value it goes to (DATA-0171), as one
    /// before-upsert rule: a save whose row stood at one value and would stand at another that no pair names is refused with a
    /// <see cref="Refusal"/>, a conflict whose word is <c>transition</c>, in a sentence naming the member, the value it stands at and the
    /// values it goes to from there, each worded as itself and a null as <c>none</c>. A save that leaves the member as it stands passes,
    /// and so does one with no row as it stood. The rule judges the member as it stands when the rule runs, so declare it after any rule
    /// that sets the member.
    /// <code>Order.Lifecycle.Transitions(order => order.Status, (Status.Open, Status.Shipped), (Status.Open, Status.Cancelled));</code>
    /// </summary>
    public EntityLifecycleBuilder<TEntity> Transitions<TState>(
        Expression<Func<TEntity, TState>> member, params (TState From, TState To)[] transitions)
        => Transitions(member, static value => $"{value}", transitions);

    /// <summary>Declares the transitions <paramref name="member"/> takes, as <see cref="Transitions{TState}(Expression{Func{TEntity, TState}}, ValueTuple{TState, TState}[])"/>
    /// does, its refusal wording each value by <paramref name="word"/>, as a client sends it, and a null as <c>none</c>.
    /// <code>Order.Lifecycle.Transitions(order => order.Status, status => status.ToString().ToLowerInvariant(), (Status.Open, Status.Shipped));</code>
    /// </summary>
    public EntityLifecycleBuilder<TEntity> Transitions<TState>(
        Expression<Func<TEntity, TState>> member, Func<TState, string> word, params (TState From, TState To)[] transitions)
    {
        ArgumentNullException.ThrowIfNull(word);
        ArgumentNullException.ThrowIfNull(transitions);
        if (member?.Body is not MemberExpression { Member.Name: var name })
            throw new ArgumentException($"Name the member of {typeof(TEntity).Name} whose transitions these are, as entity => entity.Status.", nameof(member));
        var read = member.Compile();
        var table = transitions.ToArray();
        string Worded(TState value) => value is null ? "none" : word(value);
        return BeforeUpsert(context =>
        {
            if (context.Prior is null) return context.Proceed();
            var (from, to) = (read(context.Prior), read(context.Current));
            if (EqualityComparer<TState>.Default.Equals(from, to) || table.Contains((from, to))) return context.Proceed();
            var next = table.Where(pair => EqualityComparer<TState>.Default.Equals(pair.From, from)).Select(pair => Worded(pair.To)).ToArray();
            throw new Refusal(Reason.Conflict(Constants.Lifecycle.Transition, $"{name} does not go from {Worded(from)} to {Worded(to)}; " +
                (next.Length == 0 ? $"nothing follows {Worded(from)}." : $"from {Worded(from)} it goes to {string.Join(" or ", next)}.")));
        });
    }

    /// <summary>
    /// Declares a declarative state machine over <paramref name="member"/>, enforcing allowed initial states,
    /// transition rules, guards, stamps, and per-transition post-commit hooks.
    /// </summary>
    public EntityStateMachineBuilder<TEntity, TState> States<TState>(Expression<Func<TEntity, TState>> member)
    {
        var (propertyName, getter, setter) = EntityStateMachineMetadata<TEntity, TState>.CompileAccessors(member);
        var plan = Plan();
        var metadata = plan.GetOrAddStateMachine(propertyName, getter, setter);
        return new EntityStateMachineBuilder<TEntity, TState>(plan, metadata);
    }

    /// <summary>
    /// Declares a declarative state machine over <paramref name="member"/> via a configuration callback.
    /// </summary>
    public EntityLifecycleBuilder<TEntity> States<TState>(
        Expression<Func<TEntity, TState>> member,
        Action<EntityStateMachineBuilder<TEntity, TState>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(States(member));
        return this;
    }

    public EntityLifecycleBuilder<TEntity> AfterUpsert(Func<EntityLifecycleContext<TEntity>, ValueTask> handler)
    {
        Plan().AddAfterUpsert(handler ?? throw new ArgumentNullException(nameof(handler)));
        return this;
    }

    public EntityLifecycleBuilder<TEntity> AfterUpsert(Action<EntityLifecycleContext<TEntity>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AfterUpsert(ctx => { handler(ctx); return ValueTask.CompletedTask; });
    }

    public EntityLifecycleBuilder<TEntity> BeforeRemove(
        Func<EntityLifecycleContext<TEntity>, ValueTask<EntityLifecycleResult>> handler)
    {
        Plan().AddBeforeRemove(handler ?? throw new ArgumentNullException(nameof(handler)));
        return this;
    }

    public EntityLifecycleBuilder<TEntity> BeforeRemove(
        Func<EntityLifecycleContext<TEntity>, EntityLifecycleResult> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return BeforeRemove(ctx => new ValueTask<EntityLifecycleResult>(handler(ctx)));
    }

    public EntityLifecycleBuilder<TEntity> AfterRemove(Func<EntityLifecycleContext<TEntity>, ValueTask> handler)
    {
        Plan().AddAfterRemove(handler ?? throw new ArgumentNullException(nameof(handler)));
        return this;
    }

    public EntityLifecycleBuilder<TEntity> AfterRemove(Action<EntityLifecycleContext<TEntity>> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return AfterRemove(ctx => { handler(ctx); return ValueTask.CompletedTask; });
    }

    /// <summary>Declares an entity-level validation rule evaluated during persistence without triggering a prior read.</summary>
    public EntityLifecycleBuilder<TEntity> Rule(Func<TEntity, bool> predicate, string message)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Plan().AddRule(new EntityLifecycleRule(null, entity => predicate((TEntity)entity), message));
        return this;
    }

    /// <summary>Declares a field-targeted validation rule evaluated during persistence without triggering a prior read.</summary>
    public EntityLifecycleBuilder<TEntity> Rule(string field, Func<TEntity, bool> predicate, string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Plan().AddRule(new EntityLifecycleRule(CamelPath(field), entity => predicate((TEntity)entity), message));
        return this;
    }

    /// <summary>Declares a member-targeted validation rule evaluated during persistence without triggering a prior read.</summary>
    public EntityLifecycleBuilder<TEntity> Rule<TValue>(
        Expression<Func<TEntity, TValue>> member,
        Func<TEntity, bool> predicate,
        string message)
    {
        ArgumentNullException.ThrowIfNull(member);
        ArgumentNullException.ThrowIfNull(predicate);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        var body = member.Body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Operand: var operand }
            ? operand
            : member.Body;
        if (body is not MemberExpression { Member: var info })
            throw new ArgumentException($"Name the member of {typeof(TEntity).Name} that this rule validates, as entity => entity.Property.", nameof(member));
        var wireField = info.GetCustomAttribute<JsonPropertyNameAttribute>(inherit: true)?.Name
            ?? JsonNamingPolicy.CamelCase.ConvertName(info.Name);
        Plan().AddRule(new EntityLifecycleRule(wireField, entity => predicate((TEntity)entity), message));
        return this;
    }

    private static string CamelPath(string key)
    {
        if (!key.Contains('.', StringComparison.Ordinal))
            return JsonNamingPolicy.CamelCase.ConvertName(key);
        return string.Join('.', key.Split('.').Select(static segment =>
            segment.Length == 0 ? segment : JsonNamingPolicy.CamelCase.ConvertName(segment)));
    }

    private EntityLifecyclePlan<TEntity> Plan()
    {
        if (_plan is not null) return _plan;

        var services = KoanCompositionScope.RequireServices($"{typeof(TEntity).Name}.Lifecycle");
        var existing = services
            .Where(d => d.ServiceType == typeof(EntityLifecyclePlan<TEntity>))
            .Select(d => d.ImplementationInstance)
            .OfType<EntityLifecyclePlan<TEntity>>()
            .LastOrDefault();
        if (existing is not null) return existing;

        var plan = new EntityLifecyclePlan<TEntity>();
        services.AddSingleton(plan);
        services.AddSingleton<IEntityLifecyclePlan>(plan);
        services.AddSingleton<IEntityStateMachineCatalog>(plan);
        return plan;
    }
}
