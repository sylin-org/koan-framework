using Koan.Data.Core.Outbox;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.MultiNodeContention.Support;

/// <summary>
/// Wraps every outbox handler a replica's composition registered (the framework's own, such as the Jobs enqueue
/// handler), so a spec can watch or interrupt real dispatches without replacing what they do.
/// </summary>
internal static class OutboxHandlerDecoration
{
    public static void Decorate(IServiceCollection services, Func<IKoanOutboxHandler, IKoanOutboxHandler> wrap)
    {
        var registered = services.Where(static descriptor => descriptor.ServiceType == typeof(IKoanOutboxHandler)).ToList();
        foreach (var descriptor in registered)
        {
            services.Remove(descriptor);
            services.AddSingleton<IKoanOutboxHandler>(provider => wrap(Resolve(provider, descriptor)));
        }
    }

    private static IKoanOutboxHandler Resolve(IServiceProvider provider, ServiceDescriptor descriptor)
        => descriptor.ImplementationInstance as IKoanOutboxHandler
            ?? (descriptor.ImplementationFactory is { } factory
                ? (IKoanOutboxHandler)factory(provider)
                : (IKoanOutboxHandler)ActivatorUtilities.CreateInstance(provider, descriptor.ImplementationType!));
}

/// <summary>A live replica's real handler, watched: each dispatch that returns is recorded by entry id and replica.</summary>
internal sealed class ObservedOutboxHandler(IKoanOutboxHandler inner, string replica, DeliveryRecorder recorder) : IKoanOutboxHandler
{
    public string Kind => inner.Kind;

    public async Task DispatchAsync(KoanOutboxEntry entry, CancellationToken ct)
    {
        await inner.DispatchAsync(entry, ct).ConfigureAwait(false);
        recorder.Record(entry.Id, replica);
    }
}

/// <summary>
/// The real handler of a replica that dies after dispatch and before settle: the dispatch runs to completion (for the
/// Jobs handler, the job is appended to the ledger), the handler reports it, and then does not return, so its replica
/// never deletes the outbox entry - exactly what a process killed between dispatch and settle leaves behind. The wait
/// honours the dispatch token, and <see cref="Kill"/> ends it once the spec no longer needs the entry stranded, so the
/// dead replica's pending save never outlives its spec in the shared test process.
/// </summary>
internal sealed class DiesBeforeSettleOutboxHandler(IKoanOutboxHandler inner) : IKoanOutboxHandler
{
    private readonly TaskCompletionSource<KoanOutboxEntry> _dispatched = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _never = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _dispatches;

    public string Kind => inner.Kind;

    /// <summary>The entry whose dispatch completed before the replica died.</summary>
    public Task<KoanOutboxEntry> Dispatched => _dispatched.Task;

    public int Dispatches => Volatile.Read(ref _dispatches);

    /// <summary>
    /// Ends the hung dispatch with a fault. Call it only after another replica has settled the entry: the dead replica's
    /// failure bookkeeping is fenced on the owner and revision it claimed (DATA-0184), so it then writes nothing.
    /// </summary>
    public void Kill() => _never.TrySetException(new InvalidOperationException(ReplicaDiedMessage));

    private const string ReplicaDiedMessage = "The replica died between dispatch and settle.";

    public async Task DispatchAsync(KoanOutboxEntry entry, CancellationToken ct)
    {
        Interlocked.Increment(ref _dispatches);
        await inner.DispatchAsync(entry, ct).ConfigureAwait(false);
        _dispatched.TrySetResult(entry);
        await _never.Task.WaitAsync(ct).ConfigureAwait(false);
    }
}
