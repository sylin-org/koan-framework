namespace Koan.Core.Hosting.App;

/// <summary>
/// The application host a piece of work belongs to: the ambient provider behind Koan's terse surfaces.
/// </summary>
/// <remarks>
/// <para>
/// There is no process-wide host. A host belongs to the logical flow it was entered in, and an entry point opens that flow:
/// an application's <c>Main</c> (building a Koan host binds it to the building flow), a test (the test runner opens a flow
/// per test), a request (Koan.Web's outermost middleware), and each background owner (it enters its own host). Hosts that
/// run side by side in one process (parallel tests, several hosts in one program) never see each other.
/// </para>
/// <para>
/// A flow is shared by reference with everything that runs inside it, so a host started by an async helper still binds to
/// the flow its caller opened. Releasing a binding marks it released wherever the release runs; a released binding is
/// transparent, so an older host disposed out of order, or a host whose start failed, never leaves a dead provider behind.
/// </para>
/// </remarks>
public static class AppHost
{
    private static readonly AsyncLocal<HostFlow?> _flow = new();

    /// <summary>
    /// The provider of the host this flow belongs to, or <see langword="null"/> when the flow has no host. Use
    /// <see cref="GetRequiredService{T}"/> when the operation cannot proceed without one.
    /// </summary>
    public static IServiceProvider? Current
    {
        get
        {
            for (var flow = _flow.Value; flow is not null; flow = flow.Parent)
            {
                var provider = flow.Top;
                if (provider is not null) return provider;
            }

            return null;
        }
    }

    /// <summary>
    /// Gets a required service from the current Koan host or flow scope.
    /// </summary>
    /// <remarks>
    /// This primitive supports Koan's terse framework surfaces and advanced hosting integrations.
    /// Application business code should continue to prefer constructor injection; this method is
    /// not a general-purpose service locator.
    /// </remarks>
    /// <exception cref="KoanHostContextException">
    /// Thrown when no host is active, the active provider is disposed, or the service is absent.
    /// </exception>
    public static T GetRequiredService<T>(string operation) where T : class
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        var services = Current;
        if (services is null)
        {
            throw new KoanHostContextException(
                operation,
                typeof(T),
                KoanHostContextException.FailureKind.MissingHost);
        }

        object? service;
        try
        {
            service = services.GetService(typeof(T));
        }
        catch (ObjectDisposedException exception)
        {
            throw new KoanHostContextException(
                operation,
                typeof(T),
                KoanHostContextException.FailureKind.DisposedHost,
                exception);
        }

        return service as T
            ?? throw new KoanHostContextException(
                operation,
                typeof(T),
                KoanHostContextException.FailureKind.MissingService);
    }

    /// <summary>
    /// Opens a new flow for an entry point (a test, a request, a unit of background work). Hosts bound later in this flow,
    /// including by async helpers it calls, belong to it; the flow it was opened in stays visible behind them. Dispose to
    /// close it.
    /// </summary>
    /// <remarks>Call it synchronously on the entry's own path: an async method cannot open a flow for its caller.</remarks>
    public static IDisposable OpenFlow() => Open(provider: null);

    /// <summary>
    /// Selects <paramref name="sp"/> for the calling flow until the returned scope is disposed. Use it for work that
    /// starts outside its host's flow (a callback that does not flow <see cref="ExecutionContext"/>, a background loop, a
    /// shared test fixture) and for a spec that holds overlapping hosts and means one of them.
    /// </summary>
    public static IDisposable PushScope(IServiceProvider sp)
    {
        ArgumentNullException.ThrowIfNull(sp);
        return Open(sp);
    }

    /// <summary>
    /// Binds <paramref name="sp"/> to the calling flow until the returned binding is disposed. When the flow was opened by
    /// an entry point the binding joins it, even from an async helper; otherwise a flow is opened here. Koan binds every
    /// host it builds; integrations rarely call this directly.
    /// </summary>
    public static IDisposable Bind(IServiceProvider sp)
    {
        ArgumentNullException.ThrowIfNull(sp);
        var flow = _flow.Value;
        if (flow is null || flow.Closed)
        {
            flow = new HostFlow(Live(flow));
            _flow.Value = flow;
        }

        return flow.Bind(sp);
    }

    private static IDisposable Open(IServiceProvider? provider)
    {
        var flow = new HostFlow(Live(_flow.Value));
        if (provider is not null) flow.Bind(provider);
        _flow.Value = flow;
        return new FlowScope(flow);
    }

    private static HostFlow? Live(HostFlow? flow)
    {
        while (flow is not null && flow.Closed) flow = flow.Parent;
        return flow;
    }

    private sealed class FlowScope(HostFlow flow) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            flow.Close();
            // Only a dispose on the flow's own path can step it back; anywhere else the closed flow is already transparent.
            if (ReferenceEquals(_flow.Value, flow)) _flow.Value = Live(flow.Parent);
        }
    }

    private sealed class HostFlow(HostFlow? parent)
    {
        private readonly List<Binding> _bindings = [];
        private volatile bool _closed;

        public HostFlow? Parent { get; } = parent;

        public bool Closed => _closed;

        public IServiceProvider? Top
        {
            get
            {
                if (_closed) return null;
                lock (_bindings)
                {
                    return _bindings.Count == 0 ? null : _bindings[^1].Provider;
                }
            }
        }

        public IDisposable Bind(IServiceProvider provider)
        {
            var binding = new Binding(this, provider);
            lock (_bindings) _bindings.Add(binding);
            return binding;
        }

        public void Close() => _closed = true;

        private void Release(Binding binding)
        {
            lock (_bindings) _bindings.Remove(binding);
        }

        private sealed class Binding(HostFlow flow, IServiceProvider provider) : IDisposable
        {
            private int _released;

            public IServiceProvider Provider { get; } = provider;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _released, 1) == 0) flow.Release(this);
            }
        }
    }

    /// <summary>
    /// Gets the application identity owned by the current host or flow scope.
    /// </summary>
    /// <remarks>
    /// When no host is active, the process-level <see cref="global::Koan.Core.KoanEnv"/> snapshot is
    /// returned as a hostless fallback. Host configuration is never retained in a separate static.
    /// </remarks>
    public static ApplicationIdentitySnapshot Identity
    {
        get
        {
            var services = Current;
            if (services?.GetService(typeof(ApplicationIdentitySnapshot)) is ApplicationIdentitySnapshot identity)
            {
                return identity;
            }

            return global::Koan.Core.KoanEnv.CurrentSnapshot.Application;
        }
    }
}
