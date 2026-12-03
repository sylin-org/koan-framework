using Koan.Data.Core;
using Koan.Tenancy;

namespace Koan.Communication.AdapterSurface.Support;

public static class TransportReceiverFixtures
{
    public sealed class CopyOrder : Entity, IAmbientExempt
    {
        public string Name { get; set; } = "";
    }

    public sealed class CopyAReceiver(TransportTestState state) : IReceiveEntity<CopyOrder>
    {
        public Task Receive(CopyOrder order, CancellationToken ct)
        {
            state.CopyObservations.Enqueue("A:" + order.Name);
            order.Name = "changed-by-a";
            return Task.CompletedTask;
        }
    }

    public sealed class CopyBReceiver(TransportTestState state) : IReceiveEntity<CopyOrder>
    {
        public Task Receive(CopyOrder order, CancellationToken ct)
        {
            state.CopyObservations.Enqueue("B:" + order.Name);
            return Task.CompletedTask;
        }
    }

    public sealed class BlockingOrder : Entity, IAmbientExempt
    {
        public string Name { get; set; } = "";
    }

    public sealed class BlockingReceiver(TransportTestState state) : IReceiveEntity<BlockingOrder>
    {
        public async Task Receive(BlockingOrder order, CancellationToken ct)
        {
            state.BlockingStarted.TrySetResult(true);
            await state.BlockingRelease.Task.WaitAsync(ct);
            state.BlockingObservations.Enqueue(order.Name);
        }
    }

    public sealed class SequenceOrder : Entity, IAmbientExempt
    {
        public int Value { get; set; }
    }

    public sealed class SequenceReceiver(TransportTestState state) : IReceiveEntity<SequenceOrder>
    {
        public Task Receive(SequenceOrder order, CancellationToken ct)
        {
            state.SequenceObservations.Enqueue(order.Value);
            return Task.CompletedTask;
        }
    }

    public sealed class FilterOrder : Entity, IAmbientExempt
    {
        public bool Accepted { get; set; }
    }

    public sealed class FilterReceiver(TransportTestState state) : IReceiveEntity<FilterOrder>
    {
        public bool Where(FilterOrder order) => order.Accepted;

        public Task Receive(FilterOrder order, CancellationToken ct)
        {
            Interlocked.Increment(ref state.FilterHandled);
            return Task.CompletedTask;
        }
    }

    public sealed class TenantOrder : Entity;

    public sealed class TenantReceiver(TransportTestState state) : IReceiveEntity<TenantOrder>
    {
        public Task Receive(TenantOrder order, CancellationToken ct)
        {
            state.TenantObservations.Enqueue(Tenant.Current?.Id);
            return Task.CompletedTask;
        }
    }

    public sealed class PartitionOrder : Entity, IAmbientExempt;

    public sealed class PartitionReceiver(TransportTestState state) : IReceiveEntity<PartitionOrder>
    {
        public Task Receive(PartitionOrder order, CancellationToken ct)
        {
            state.PartitionObservations.Enqueue(EntityContext.Current?.Partition);
            return Task.CompletedTask;
        }
    }

    public sealed class FailureOrder : Entity, IAmbientExempt;

    public sealed class FailureReceiver(TransportTestState state) : IReceiveEntity<FailureOrder>
    {
        public Task Receive(FailureOrder order, CancellationToken ct)
        {
            Interlocked.Increment(ref state.FailureAttempts);
            throw new InvalidOperationException("expected receiver failure");
        }
    }

    public sealed class CancellationOrder : Entity, IAmbientExempt
    {
        public int Value { get; set; }
    }

    public sealed class CancellationReceiver(TransportTestState state) : IReceiveEntity<CancellationOrder>
    {
        public async Task Receive(CancellationOrder order, CancellationToken ct)
        {
            if (Interlocked.Increment(ref state.CancellationHandled) == 1)
            {
                state.CancellationStarted.TrySetResult(true);
                await state.CancellationRelease.Task.WaitAsync(ct);
            }
        }
    }

    public sealed class DrainOrder : Entity, IAmbientExempt;

    public sealed class DrainReceiver(TransportTestState state) : IReceiveEntity<DrainOrder>
    {
        public async Task Receive(DrainOrder order, CancellationToken ct)
        {
            state.DrainStarted.TrySetResult(true);
            await state.DrainRelease.Task.WaitAsync(ct);
            Interlocked.Increment(ref state.DrainHandled);
        }
    }

    public sealed class IsolationOrder : Entity, IAmbientExempt;

    public sealed class IsolationReceiver(TransportTestState state) : IReceiveEntity<IsolationOrder>
    {
        public Task Receive(IsolationOrder order, CancellationToken ct)
        {
            Interlocked.Increment(ref state.IsolationHandled);
            return Task.CompletedTask;
        }
    }

    public sealed class NoReceiverOrder : Entity, IAmbientExempt;

    public sealed class PoisonOrder : Entity, IAmbientExempt
    {
        public string Tag { get; set; } = "";
    }

    public sealed class PoisonReceiver(TransportTestState state) : IReceiveEntity<PoisonOrder>
    {
        public Task Receive(PoisonOrder order, CancellationToken ct)
        {
            state.PoisonAttempts.AddOrUpdate(order.Tag, 1, static (_, attempts) => attempts + 1);
            throw new InvalidOperationException("expected poison failure");
        }
    }
}
