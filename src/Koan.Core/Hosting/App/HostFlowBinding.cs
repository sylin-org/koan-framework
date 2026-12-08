using System.Diagnostics;
using Microsoft.Extensions.Hosting;

namespace Koan.Core.Hosting.App;

/// <summary>
/// Binds a Koan host to the flow that builds it, for as long as its provider lives.
/// </summary>
/// <remarks>
/// <para>
/// The standard host announces itself on the <c>Microsoft.Extensions.Hosting</c> diagnostic listener with a
/// <c>HostBuilt</c> event, raised synchronously inside <c>Build()</c> on the caller's path. That makes <c>Build()</c> the
/// application's entry: the host binds to <c>Main</c>'s flow, so code after <c>Build()</c>, <c>RunAsync()</c>, and every
/// hosted service it starts run inside it, with no application code. Hosts built in a flow an entry already opened (a
/// test) join that flow instead. A host that is not a Koan host (no <see cref="HostFlowBinding"/> registered) is ignored.
/// </para>
/// <para>
/// The binding is released when the host's root provider is disposed. A host started in a flow other than the one that
/// built it (a test factory that builds on a worker thread) enters its own flow with <see cref="AppHost.PushScope"/>.
/// </para>
/// </remarks>
public sealed class HostFlowBinding : IDisposable
{
    private const string HostingListener = "Microsoft.Extensions.Hosting";
    private const string HostBuilt = "HostBuilt";
    private static int _observing;

    private IDisposable? _binding;

    /// <summary>Subscribes once per process to the standard host's build announcements.</summary>
    internal static void EnsureObserving()
    {
        if (Interlocked.Exchange(ref _observing, 1) != 0) return;
        DiagnosticListener.AllListeners.Subscribe(new ListenerObserver());
    }

    internal void Bind(IServiceProvider services)
    {
        var binding = AppHost.Bind(services);
        Interlocked.Exchange(ref _binding, binding)?.Dispose();
    }

    /// <summary>Releases the host's binding; the root provider calls this when it is disposed.</summary>
    public void Dispose() => Interlocked.Exchange(ref _binding, null)?.Dispose();

    private sealed class ListenerObserver : IObserver<DiagnosticListener>
    {
        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == HostingListener) listener.Subscribe(new HostObserver());
        }

        public void OnCompleted() { }

        public void OnError(Exception error) { }
    }

    private sealed class HostObserver : IObserver<KeyValuePair<string, object?>>
    {
        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key != HostBuilt || value.Value is not IHost host) return;
            if (host.Services.GetService(typeof(HostFlowBinding)) is HostFlowBinding binding)
            {
                binding.Bind(host.Services);
            }
        }

        public void OnCompleted() { }

        public void OnError(Exception error) { }
    }
}
