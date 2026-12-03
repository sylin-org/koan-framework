using Koan.Core.Context;

namespace Koan.Data.SoftDelete;

/// <summary>
/// The ambient "show soft-deleted rows" slice. Inside a <c>using (T.WithDeleted())</c> scope the soft-delete read
/// filter is suppressed for <c>T</c>, so a query (or a load-before-<c>.Restore()</c>) sees that type's deleted rows.
/// Off by default and type-targeted — opening one recycle bin never reveals another entity type.
/// </summary>
internal static class SoftDeleteAmbient
{
    private sealed class ScopeFrame(Type entityType, ScopeFrame? parent)
    {
        public Type EntityType { get; } = entityType;
        public ScopeFrame? Parent { get; } = parent;
        public volatile bool Disposed;
    }

    private sealed record State(ScopeFrame? Head);

    /// <summary>Whether deleted rows for <paramref name="entityType"/> are visible in a captured context frame.</summary>
    public static bool Includes(KoanContextFrame context, Type entityType)
    {
        for (var frame = context.Get<State>()?.Head; frame is not null; frame = frame.Parent)
        {
            if (!frame.Disposed && frame.EntityType == entityType)
                return true;
        }

        return false;
    }

    /// <summary>Enter a scope where reads of one entity type include soft-deleted rows.</summary>
    public static IDisposable Enter(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        var frame = new ScopeFrame(entityType, KoanContext.Get<State>()?.Head);
        var contextScope = KoanContext.Push(new State(frame));
        return new Scope(frame, contextScope);
    }

    private sealed class Scope(ScopeFrame frame, IDisposable contextScope) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            frame.Disposed = true;
            if (!ReferenceEquals(KoanContext.Get<State>()?.Head, frame))
                return;

            contextScope.Dispose();

            var ancestor = frame.Parent;
            while (ancestor is not null && ancestor.Disposed)
                ancestor = ancestor.Parent;

            if (!ReferenceEquals(ancestor, frame.Parent))
            {
                if (ancestor is null) KoanContext.Suppress<State>();
                else KoanContext.Push(new State(ancestor));
            }
        }
    }
}
