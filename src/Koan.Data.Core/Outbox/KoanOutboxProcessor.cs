using System.Collections.Concurrent;
using System.Linq.Expressions;
using Koan.Core.Context;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Sorting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Core.Outbox;

/// <summary>
/// Claims, dispatches, retries, and cleans up <see cref="KoanOutboxEntry"/> rows.
/// </summary>
public sealed class KoanOutboxProcessor : IKoanOutboxProcessor
{
    private const int MaxErrorLength = 2048;

    private readonly IServiceProvider _services;
    private readonly IReadOnlyDictionary<string, IKoanOutboxHandler> _handlers;
    private readonly IOptions<OutboxOptions> _options;
    private readonly KoanContextCarrierRegistry? _contextCarriers;
    private readonly TimeProvider _clock;
    private readonly ILogger<KoanOutboxProcessor>? _logger;
    private readonly string _ownerId = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
    private readonly ConcurrentDictionary<OutboxStoreRoute, byte> _knownRoutes = new();

    public KoanOutboxProcessor(
        IServiceProvider services,
        IEnumerable<IKoanOutboxHandler> handlers,
        IOptions<OutboxOptions> options,
        KoanContextCarrierRegistry? contextCarriers = null,
        TimeProvider? clock = null,
        ILogger<KoanOutboxProcessor>? logger = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        ArgumentNullException.ThrowIfNull(handlers);
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _contextCarriers = contextCarriers;
        _clock = clock ?? TimeProvider.System;
        _logger = logger;

        var map = new Dictionary<string, IKoanOutboxHandler>(StringComparer.Ordinal);
        foreach (var handler in handlers)
        {
            if (handler is null || string.IsNullOrWhiteSpace(handler.Kind)) continue;
            map[handler.Kind] = handler;
        }

        _handlers = map;
    }

    internal void RememberRoute(string? source, string? adapter)
        => _knownRoutes.TryAdd(OutboxStoreRoute.Normalize(source, adapter), 0);

    internal async Task FlushCommittedAsync(IReadOnlyList<CommittedOutboxItem> items, CancellationToken ct)
    {
        if (items.Count == 0) return;

        using var hostScope = AppHost.PushScope(_services);
        foreach (var item in items)
        {
            if (ct.IsCancellationRequested) break;

            using var storeScope = EnterStoreScope(item.StoreSource, item.StoreAdapter);
            var now = _clock.GetUtcNow();
            bool claimed;
            try
            {
                claimed = await ClaimEntryAsync(item.Entry, now, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex,
                    "Failed to claim committed outbox entry '{EntryId}' (kind: {Kind}); sweeper will recover it.",
                    item.Entry.Id,
                    item.Entry.Kind);
                continue;
            }

            if (!claimed) continue;

            try
            {
                await DispatchAndSettleAsync(item.Entry, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
        }
    }

    public async Task<int> FlushPendingAsync(CancellationToken ct = default)
    {
        if (_options.Value.Mode == OutboxMode.Disabled) return 0;

        using var hostScope = AppHost.PushScope(_services);
        var routes = CollectSweepRoutes();
        var dispatched = 0;

        foreach (var route in routes)
        {
            ct.ThrowIfCancellationRequested();
            if (!ShouldSweepRoute(route)) continue;

            using var storeScope = EnterStoreScope(route.Source, route.Adapter);
            var now = _clock.GetUtcNow();
            var batchSize = Math.Max(1, _options.Value.BatchSize);
            var sort = SortBuilder<KoanOutboxEntry>.Build(static s =>
                s.OrderBy(static e => e.VisibleAt).ThenBy(static e => e.CreatedAt));

            var candidates = await Data<KoanOutboxEntry, string>.Query(
                e => e.Status == OutboxStatus.Pending
                     && e.VisibleAt <= now
                     && (e.LeaseUntil == null || e.LeaseUntil <= now),
                QueryDefinition.All.WithSort(sort).WithPagination(1, batchSize),
                ct).ConfigureAwait(false);

            foreach (var candidate in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (!await ClaimEntryAsync(candidate, now, ct).ConfigureAwait(false))
                    continue;

                if (await DispatchAndSettleAsync(candidate, ct).ConfigureAwait(false))
                    dispatched++;
            }
        }

        return dispatched;
    }

    private List<OutboxStoreRoute> CollectSweepRoutes()
    {
        var seen = new HashSet<OutboxStoreRoute>();
        var routes = new List<OutboxStoreRoute>();

        void Add(OutboxStoreRoute route)
        {
            if (seen.Add(route)) routes.Add(route);
        }

        if (EntityContext.Current is { } current &&
            (!string.IsNullOrWhiteSpace(current.Source) || !string.IsNullOrWhiteSpace(current.Adapter)))
        {
            Add(OutboxStoreRoute.Normalize(current.Source, current.Adapter));
        }

        Add(default);

        foreach (var known in _knownRoutes.Keys)
            Add(known);

        return routes;
    }

    private bool ShouldSweepRoute(OutboxStoreRoute route)
    {
        var mode = _options.Value.Mode;
        if (mode == OutboxMode.Disabled) return false;

        var registry = _services.GetService<DataSourceRegistry>();
        var providers = _services.GetService<DataProviderCatalog>();
        if (registry is null || providers is null) return false;

        using var scope = EnterStoreScope(route.Source, route.Adapter);
        try
        {
            var binding = AdapterResolver.ResolveDecisionForContext(_services, registry).Binding;
            if (binding is null) return false;
            if (mode == OutboxMode.Enabled) return true;
            return IsDurableAdapter(binding.Plan.Adapter);
        }
        catch (Exception ex) when (ex is AdapterResolutionException or InvalidOperationException)
        {
            return false;
        }
    }

    internal static bool IsDurableAdapter(string? adapter)
        => !string.IsNullOrWhiteSpace(adapter)
           && !string.Equals(adapter, "inmemory", StringComparison.OrdinalIgnoreCase)
           && !string.Equals(adapter, "json", StringComparison.OrdinalIgnoreCase);

    private static IDisposable EnterStoreScope(string? source, string? adapter)
        => EntityContext.With(
            source: source ?? "",
            adapter: adapter ?? "",
            partition: "",
            preserveTransaction: false,
            clearCacheBehavior: true);

    private async Task<bool> ClaimEntryAsync(KoanOutboxEntry entry, DateTimeOffset now, CancellationToken ct)
    {
        var readRevision = entry.Revision;
        var lease = _options.Value.LeaseDuration;
        if (lease <= TimeSpan.Zero) lease = TimeSpan.FromSeconds(60);

        entry.Owner = _ownerId;
        entry.LeaseUntil = now + lease;
        entry.Revision = Guid.NewGuid();

        try
        {
            var cas = Data<KoanOutboxEntry, string>.As<IConditionalWriteRepository<KoanOutboxEntry, string>>();
            bool claimed;
            if (cas is not null)
            {
                Expression<Func<KoanOutboxEntry, bool>> guardExpr = e =>
                    e.Status == OutboxStatus.Pending && e.Revision == readRevision;
                var guard = LinqFilterCompiler.Compile(guardExpr);
                claimed = await cas.ConditionalReplaceAsync(entry, guard, ct).ConfigureAwait(false);
            }
            else
            {
                var stored = await Data<KoanOutboxEntry, string>.Get(entry.Id, ct).ConfigureAwait(false);
                if (stored is null || stored.Status != OutboxStatus.Pending || stored.Revision != readRevision)
                {
                    claimed = false;
                }
                else
                {
                    await Data<KoanOutboxEntry, string>.Upsert(entry, ct).ConfigureAwait(false);
                    claimed = true;
                }
            }

            if (!claimed)
            {
                entry.Revision = readRevision;
            }

            return claimed;
        }
        catch
        {
            entry.Revision = readRevision;
            throw;
        }
    }

    private async Task<bool> DispatchAndSettleAsync(KoanOutboxEntry entry, CancellationToken ct)
    {
        try
        {
            if (!_handlers.TryGetValue(entry.Kind, out var handler))
                throw new InvalidOperationException($"No IKoanOutboxHandler registered for outbox kind '{entry.Kind}'.");

            IDisposable? carrierScope = null;
            IDisposable? routeScope = null;
            try
            {
                carrierScope = _contextCarriers?.Restore(entry.CapturedCarriers, ContextIngressTrust.HostTrusted);
                routeScope = EntityContext.With(
                    source: entry.RouteSource ?? "",
                    adapter: entry.RouteAdapter ?? "",
                    partition: entry.RoutePartition ?? "",
                    preserveTransaction: false,
                    clearCacheBehavior: true);

                await handler.DispatchAsync(entry, ct).ConfigureAwait(false);
            }
            finally
            {
                try { routeScope?.Dispose(); }
                finally { carrierScope?.Dispose(); }
            }

            await Data<KoanOutboxEntry, string>.Delete(entry.Id, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex,
                "Outbox dispatch failed for entry '{EntryId}' (kind: {Kind}, attempt: {Attempt}).",
                entry.Id,
                entry.Kind,
                entry.Attempts + 1);

            var now = _clock.GetUtcNow();
            entry.Attempts += 1;
            entry.LastError = TruncateError(ex.Message);
            entry.Owner = null;
            entry.LeaseUntil = null;
            entry.Revision = Guid.NewGuid();

            var maxAttempts = Math.Max(1, _options.Value.MaxAttempts);
            if (entry.Attempts >= maxAttempts)
            {
                entry.Status = OutboxStatus.Dead;
            }
            else
            {
                entry.Status = OutboxStatus.Pending;
                entry.VisibleAt = now + ComputeBackoff(entry.Attempts);
            }

            try
            {
                await Data<KoanOutboxEntry, string>.Upsert(entry, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception saveEx)
            {
                _logger?.LogError(saveEx,
                    "Failed to persist retry metadata for outbox entry '{EntryId}' (kind: {Kind}).",
                    entry.Id,
                    entry.Kind);
            }

            return false;
        }
    }

    private static TimeSpan ComputeBackoff(int attempts)
    {
        var exponent = Math.Min(Math.Max(0, attempts - 1), 8);
        var seconds = Math.Min(300, 1 << exponent);
        return TimeSpan.FromSeconds(seconds);
    }

    private static string TruncateError(string? message)
    {
        if (string.IsNullOrEmpty(message)) return "Outbox dispatch failed.";
        return message.Length <= MaxErrorLength ? message : message[..MaxErrorLength];
    }

    internal readonly record struct CommittedOutboxItem(
        KoanOutboxEntry Entry,
        string? StoreSource,
        string? StoreAdapter);

    internal readonly record struct OutboxStoreRoute(string? Source, string? Adapter)
    {
        public static OutboxStoreRoute Normalize(string? source, string? adapter)
            => new(
                string.IsNullOrWhiteSpace(source) ? null : source.Trim(),
                string.IsNullOrWhiteSpace(adapter) ? null : adapter.Trim().ToLowerInvariant());
    }
}
