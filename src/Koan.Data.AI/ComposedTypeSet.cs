namespace Koan.Data.AI;

/// <summary>The ordered Entity types of one host's plan and their async subset, read as snapshots.</summary>
internal sealed class ComposedTypeSet(Func<Type, bool> isAsync)
{
    private readonly object _gate = new();
    private readonly List<Type> _types = [];
    private Type[]? _all;
    private Type[]? _async;

    public IReadOnlyList<Type> All
    {
        get
        {
            lock (_gate) return _all ??= _types.ToArray();
        }
    }

    public IReadOnlyList<Type> Async
    {
        get
        {
            lock (_gate) return _async ??= _types.Where(isAsync).ToArray();
        }
    }

    public bool Contains(Type type)
    {
        lock (_gate) return _types.Contains(type);
    }

    public void Add(Type type)
    {
        lock (_gate)
        {
            if (_types.Contains(type)) return;
            _types.Add(type);
            _all = null;
            _async = null;
        }
    }
}
