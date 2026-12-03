using Koan.Data.Core.Model;

namespace Koan.Data.Core.Lifecycle;

/// <summary>Runtime state shared by the handlers for one entity persistence operation.</summary>
public sealed class EntityLifecycleContext<TEntity> where TEntity : class
{
    private readonly Dictionary<string, object?> _protectedSnapshots = new(StringComparer.Ordinal);
    private readonly Dictionary<string, object?> _items = new(StringComparer.Ordinal);

    internal EntityLifecycleContext(
        TEntity current,
        EntityLifecycleOperation operation,
        TEntity? prior,
        CancellationToken cancellationToken)
    {
        Current = current ?? throw new ArgumentNullException(nameof(current));
        Operation = operation;
        Prior = prior;
        CancellationToken = cancellationToken;
    }

    public TEntity Current { get; internal set; }
    public EntityLifecycleOperation Operation { get; }
    /// <summary>The visible persisted value captured before this operation, or null for an insert-only
    /// attempt or a missing visible row. Null is not proof that the physical identity is absent.</summary>
    public TEntity? Prior { get; }
    public CancellationToken CancellationToken { get; }
    public IDictionary<string, object?> Items => _items;

    /// <summary>Protects a readable property from mutation by this and subsequent handlers.</summary>
    public void Protect(string propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
            throw new ArgumentException("Property name must be provided.", nameof(propertyName));
        if (Member(propertyName) is not { } member)
            throw new InvalidOperationException(
                $"Property '{propertyName}' does not exist on {typeof(TEntity).Name} or is not readable.");
        _protectedSnapshots[propertyName] = member.Get(Current);
    }

    /// <summary>Protects every public readable property from mutation.</summary>
    public void ProtectAll()
    {
        if (!EntityDescriptor.TryFor(typeof(TEntity), out var descriptor)) return;
        foreach (var member in descriptor.Members)
            _protectedSnapshots[member.Name] = member.Get(Current);
    }

    public void AllowMutation(string propertyName)
    {
        if (string.IsNullOrWhiteSpace(propertyName))
            throw new ArgumentException("Property name must be provided.", nameof(propertyName));
        _protectedSnapshots.Remove(propertyName);
    }

    public EntityLifecycleResult Proceed() => EntityLifecycleResult.Proceed();
    public EntityLifecycleResult Cancel(string reason, string? code = null) =>
        EntityLifecycleResult.Cancel(reason, code);

    internal void ValidateProtection()
    {
        foreach (var (name, snapshot) in _protectedSnapshots)
        {
            if (Member(name) is { } member && !Equals(member.Get(Current), snapshot))
                throw new InvalidOperationException(
                    $"Entity field '{name}' is protected and cannot be mutated during lifecycle execution.");
        }
    }

    internal void UpdateCurrent(TEntity current) =>
        Current = current ?? throw new ArgumentNullException(nameof(current));

    /// <summary>
    /// NK-014: re-capture every protected member from <see cref="Current"/> once the write has persisted it. The write
    /// plan stamps identity, [Timestamp] and contributor values after the before-handlers ran; those are the
    /// framework's changes, not a handler's, so after-handlers are checked against what was stored.
    /// </summary>
    internal void RebaseProtection()
    {
        if (_protectedSnapshots.Count == 0) return;
        foreach (var name in _protectedSnapshots.Keys.ToArray())
            if (Member(name) is { } member)
                _protectedSnapshots[name] = member.Get(Current);
    }

    // The descriptor's member of exactly this name (the descriptor's own lookup ignores case).
    private static EntityMember? Member(string name)
        => EntityDescriptor.TryFor(typeof(TEntity), out var descriptor)
           && descriptor.Member(name) is { } member
           && string.Equals(member.Name, name, StringComparison.Ordinal)
            ? member
            : null;
}
