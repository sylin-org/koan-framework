using System;
using System.Threading;
using Koan.Cache.Abstractions.Primitives;
using Koan.Cache.Abstractions.Stores;

namespace Koan.Cache.Scope;

internal sealed class CacheScopeAccessor : ICacheScopeAccessor
{
    private sealed record Node(CacheScopeContext Context, Node? Parent);

    private readonly AsyncLocal<Node?> _scopes = new();

    public CacheScopeContext Current => _scopes.Value?.Context ?? CacheScopeContext.Empty;

    public CacheScopeContext Push(string scopeId, string? region)
    {
        var context = new CacheScopeContext(scopeId, region);
        _scopes.Value = new Node(context, _scopes.Value);
        return context;
    }

    public void Pop(CacheScopeContext context)
    {
        var head = _scopes.Value;
        if (head is null)
        {
            return;
        }

        var current = head.Context;
        if (!ReferenceEquals(current, context) && (current.ScopeId != context.ScopeId || current.Region != context.Region))
        {
            throw new InvalidOperationException("Attempted to pop a cache scope that is not the current scope.");
        }

        _scopes.Value = head.Parent;
    }
}
