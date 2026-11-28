using Koan.Core.Context;
using Koan.Core.Hosting.App;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Transactions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Core.Outbox;

/// <summary>
/// Enlists <see cref="KoanOutboxEntry"/> rows into the active transaction and schedules immediate post-commit dispatch.
/// </summary>
public sealed class KoanOutboxWriter
{
    private readonly IServiceProvider _services;
    private readonly KoanOutboxProcessor _processor;
    private readonly IOptions<OutboxOptions> _options;
    private readonly KoanContextCarrierRegistry? _contextCarriers;
    private readonly TimeProvider _clock;

    public KoanOutboxWriter(
        IServiceProvider services,
        KoanOutboxProcessor processor,
        IOptions<OutboxOptions> options,
        KoanContextCarrierRegistry? contextCarriers = null,
        TimeProvider? clock = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _processor = processor ?? throw new ArgumentNullException(nameof(processor));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _contextCarriers = contextCarriers;
        _clock = clock ?? TimeProvider.System;
    }

    public bool ShouldUseOutbox() => ShouldUseOutbox(EntityContext.UncommittedScope);

    public bool ShouldUseOutbox(ITransactionCoordinator? scope)
    {
        if (scope is null || scope.IsCompleted) return false;

        var mode = _options.Value.Mode;
        if (mode == OutboxMode.Disabled) return false;
        if (mode == OutboxMode.Enabled) return true;

        var binding = ResolveRouteBinding(scope);
        return binding is not null && KoanOutboxProcessor.IsDurableAdapter(binding.Plan.Adapter);
    }

    public async Task<bool> TryEnqueueAsync(string kind, string payloadJson, CancellationToken ct = default)
    {
        var scope = EntityContext.UncommittedScope;
        if (!ShouldUseOutbox(scope)) return false;

        await EnqueueAsync(scope!, kind, payloadJson, ct).ConfigureAwait(false);
        return true;
    }

    public async Task<KoanOutboxEntry> EnqueueAsync(
        ITransactionCoordinator scope,
        string kind,
        string payloadJson,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(payloadJson);

        var originalContext = EntityContext.Current;
        var capturedBag = _contextCarriers?.Capture();
        Dictionary<string, string>? capturedCarriers = capturedBag is { Count: > 0 }
            ? new Dictionary<string, string>(capturedBag, StringComparer.Ordinal)
            : null;

        var (outboxSource, outboxAdapter) = ResolveWriteTarget(scope, originalContext);
        var now = _clock.GetUtcNow();

        var entry = new KoanOutboxEntry
        {
            Kind = kind,
            PayloadJson = payloadJson,
            CapturedCarriers = capturedCarriers,
            RouteSource = originalContext?.Source,
            RouteAdapter = originalContext?.Adapter,
            RoutePartition = originalContext?.Partition,
            Status = OutboxStatus.Pending,
            VisibleAt = now,
            CreatedAt = now,
            Attempts = 0,
            Revision = Guid.NewGuid()
        };
        _ = entry.Id;

        using var hostScope = AppHost.Current is null ? AppHost.PushScope(_services) : null;
        using (EntityContext.With(
            source: outboxSource ?? "",
            adapter: outboxAdapter ?? "",
            partition: "",
            preserveTransaction: true))
        {
            await Data<KoanOutboxEntry, string>.Upsert(entry, ct).ConfigureAwait(false);
        }

        _processor.RememberRoute(outboxSource, outboxAdapter);
        OutboxCommitBatch.For(scope, _processor).Add(entry, outboxSource, outboxAdapter);
        return entry;
    }

    private DataRouteBinding? ResolveRouteBinding(ITransactionCoordinator scope)
    {
        var registry = _services.GetService<DataSourceRegistry>();
        var providers = _services.GetService<DataProviderCatalog>();
        if (registry is null || providers is null) return null;

        var current = EntityContext.Current;
        IDisposable? aligned = null;
        if (string.IsNullOrWhiteSpace(current?.Source) &&
            string.IsNullOrWhiteSpace(current?.Adapter) &&
            scope is TransactionCoordinator tc &&
            tc.ActiveNativeRoute is var (adapter, source))
        {
            var isDefault = string.Equals(source, "Default", StringComparison.OrdinalIgnoreCase);
            aligned = EntityContext.With(
                source: isDefault ? "" : source,
                adapter: isDefault ? adapter : "",
                partition: "",
                preserveTransaction: false);
        }

        try
        {
            return AdapterResolver.ResolveDecisionForContext(_services, registry).Binding;
        }
        catch (Exception ex) when (ex is AdapterResolutionException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            aligned?.Dispose();
        }
    }

    private static (string? Source, string? Adapter) ResolveWriteTarget(
        ITransactionCoordinator scope,
        EntityContext.ContextState? originalContext)
    {
        if (!string.IsNullOrWhiteSpace(originalContext?.Source))
            return (originalContext.Source, null);

        if (!string.IsNullOrWhiteSpace(originalContext?.Adapter))
            return (null, originalContext.Adapter);

        if (scope is TransactionCoordinator tc && tc.ActiveNativeRoute is var (adapter, source))
        {
            return string.Equals(source, "Default", StringComparison.OrdinalIgnoreCase)
                ? (null, adapter)
                : (source, null);
        }

        return (null, null);
    }

    private sealed class OutboxCommitBatch
    {
        private static readonly object ResourceKey = new();

        private readonly object _gate = new();
        private readonly List<KoanOutboxProcessor.CommittedOutboxItem> _items = [];

        private OutboxCommitBatch() { }

        public static OutboxCommitBatch For(ITransactionCoordinator scope, KoanOutboxProcessor processor)
            => scope.GetOrAddCommitResource(ResourceKey, coordinator =>
            {
                var batch = new OutboxCommitBatch();
                coordinator.AfterCommit(ct => batch.FlushAsync(processor, ct));
                return batch;
            });

        public void Add(KoanOutboxEntry entry, string? storeSource, string? storeAdapter)
        {
            lock (_gate)
            {
                _items.Add(new KoanOutboxProcessor.CommittedOutboxItem(entry, storeSource, storeAdapter));
            }
        }

        private Task FlushAsync(KoanOutboxProcessor processor, CancellationToken ct)
        {
            KoanOutboxProcessor.CommittedOutboxItem[] batch;
            lock (_gate)
            {
                if (_items.Count == 0) return Task.CompletedTask;
                batch = [.. _items];
                _items.Clear();
            }

            return processor.FlushCommittedAsync(batch, ct);
        }
    }
}
