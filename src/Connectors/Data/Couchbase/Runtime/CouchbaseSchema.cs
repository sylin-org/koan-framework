using Couchbase;
using Couchbase.Core.Exceptions;
using Couchbase.Management.Collections;
using Couchbase.Query;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Sources;

namespace Koan.Data.Connector.Couchbase.Runtime;

internal readonly record struct CouchbaseContainer(string Scope, string Collection)
{
    internal string Qualified(string bucket) =>
        $"{CouchbasePath.Quote(bucket)}.{CouchbasePath.Quote(Scope)}.{CouchbasePath.Quote(Collection)}";
}

internal sealed record CouchbaseDeclaredIndex(string Name, IReadOnlyList<string> Terms, bool Unique);

internal sealed class CouchbaseSchema(
    CouchbaseRoute route,
    CouchbaseClusters resources,
    IReadOnlyList<CouchbaseDeclaredIndex> declared)
{
    private static readonly TimeSpan KeyspaceVisibilityWindow = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan KeyspaceVisibilityInterval = TimeSpan.FromMilliseconds(100);

    private readonly object _gate = new();
    private readonly Dictionary<CouchbaseContainer, Lazy<Task>> _queryReady = new();

    internal async ValueTask<DataTargetValidation> Validate(CouchbaseContainer container, CancellationToken ct)
    {
        var exists = await Exists(container, ct).ConfigureAwait(false);
        return exists
            ? DataTargetValidation.Present
            : DataTargetValidation.Missing(
                $"Couchbase collection '{route.Bucket}/{container.Scope}/{container.Collection}' does not exist.",
                "Allow automatic provisioning or create the target scope/collection before accessing an external Couchbase source.");
    }

    internal async ValueTask<StepVerdict> Provision(CouchbaseContainer container, CancellationToken ct)
    {
        if (route.StorageLifecycle == StorageLifecycle.External)
            return await Verify(container, ct).ConfigureAwait(false);

        var target = await resources.Target(route, ct).ConfigureAwait(false);
        var scopes = await target.Bucket.Collections.GetAllScopesAsync().WaitAsync(ct).ConfigureAwait(false);
        var scope = scopes.SingleOrDefault(value => string.Equals(value.Name, container.Scope, StringComparison.Ordinal));
        var exists = scope?.Collections.Any(value =>
            string.Equals(value.Name, container.Collection, StringComparison.Ordinal)) == true;
        if (exists) return StepVerdict.Fine;

        route.Plan.Demand(DataOperationEffect.SchemaOrAdmin, "create Couchbase scope/collection");
        if (scope is null)
        {
            try { await target.Bucket.Collections.CreateScopeAsync(container.Scope).WaitAsync(ct).ConfigureAwait(false); }
            catch (ScopeExistsException) { }
        }
        try
        {
            await target.Bucket.Collections.CreateCollectionAsync(
                container.Scope,
                container.Collection,
                new CreateCollectionSettings()).WaitAsync(ct).ConfigureAwait(false);
        }
        catch (CollectionExistsException) { }

        return StepVerdict.Fine;
    }

    internal async ValueTask<StepVerdict> Verify(CouchbaseContainer container, CancellationToken ct)
    {
        var exists = await Exists(container, ct).ConfigureAwait(false);
        return exists
            ? StepVerdict.Fine
            : StepVerdict.CouldNot(
                AdapterReason.MissingDependency,
                $"Couchbase collection '{route.Bucket}/{container.Scope}/{container.Collection}' does not exist.",
                "Create the scope/collection outside Koan or select StorageLifecycle=Managed.");
    }

    internal Task EnsureQueryReady(CouchbaseContainer container, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (route.StorageLifecycle == StorageLifecycle.External)
            return Task.CompletedTask;

        Lazy<Task> entry;
        lock (_gate)
        {
            if (!_queryReady.TryGetValue(container, out entry!))
            {
                if (_queryReady.Count >= Infrastructure.Constants.MaximumContainersPerRoute * 2)
                    throw new InvalidOperationException(
                        $"Couchbase reached the bounded query-readiness limit for '{typeof(CouchbaseSchema).Name}'.");
                entry = new Lazy<Task>(
                    () => EnsureQueryReadyCore(container, ct),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                _queryReady.Add(container, entry);
            }
        }
        return Observe(container, entry);
    }

    internal async Task EnsureIndexes(
        CouchbaseContainer container,
        IReadOnlyList<CouchbaseDeclaredIndex> indexes,
        CancellationToken ct)
    {
        if (indexes.Count == 0 || route.StorageLifecycle == StorageLifecycle.External)
            return;

        var target = await resources.Target(route, ct).ConfigureAwait(false);
        route.Plan.Demand(DataOperationEffect.SchemaOrAdmin, "create Couchbase secondary index");
        foreach (var index in indexes)
            await CreateSecondaryIndex(target, container, index, ct).ConfigureAwait(false);
    }

    private async Task<bool> Exists(CouchbaseContainer container, CancellationToken ct)
    {
        var target = await resources.Target(route, ct).ConfigureAwait(false);
        var scopes = await target.Bucket.Collections.GetAllScopesAsync().WaitAsync(ct).ConfigureAwait(false);
        var scope = scopes.SingleOrDefault(value => string.Equals(value.Name, container.Scope, StringComparison.Ordinal));
        return scope?.Collections.Any(value =>
            string.Equals(value.Name, container.Collection, StringComparison.Ordinal)) == true;
    }

    private async Task Observe(CouchbaseContainer key, Lazy<Task> entry)
    {
        try { await entry.Value.ConfigureAwait(false); }
        catch
        {
            lock (_gate)
                if (_queryReady.TryGetValue(key, out var current) && ReferenceEquals(current, entry))
                    _queryReady.Remove(key);
            throw;
        }
    }

    private async Task EnsureQueryReadyCore(CouchbaseContainer container, CancellationToken ct)
    {
        var target = await resources.Target(route, ct).ConfigureAwait(false);
        route.Plan.Demand(DataOperationEffect.SchemaOrAdmin, "create Couchbase query index");
        var primary = $"CREATE PRIMARY INDEX IF NOT EXISTS ON {container.Qualified(route.Bucket)} USING GSI";
        await ExecuteIndexStatement(target, primary, ct).ConfigureAwait(false);
        foreach (var index in declared)
            await CreateSecondaryIndex(target, container, index, ct).ConfigureAwait(false);
    }

    private Task CreateSecondaryIndex(
        CouchbaseTarget target,
        CouchbaseContainer container,
        CouchbaseDeclaredIndex index,
        CancellationToken ct)
    {
        var statement =
            $"CREATE INDEX IF NOT EXISTS " +
            $"{CouchbasePath.Quote(index.Name)} ON {container.Qualified(route.Bucket)} " +
            $"({string.Join(", ", index.Terms)}) USING GSI";
        return ExecuteIndexStatement(target, statement, ct);
    }

    private async Task ExecuteIndexStatement(CouchbaseTarget target, string statement, CancellationToken ct)
    {
        var deadline = DateTimeOffset.UtcNow + KeyspaceVisibilityWindow;
        while (true)
        {
            try
            {
                var result = await target.Cluster.QueryAsync<dynamic>(statement, options =>
                    options.Readonly(false).Timeout(route.QueryTimeout)).ConfigureAwait(false);
                await foreach (var _ in result.Rows.WithCancellation(ct).ConfigureAwait(false)) { }
                return;
            }
            catch (IndexFailureException) when (DateTimeOffset.UtcNow < deadline)
            {
                await Task.Delay(KeyspaceVisibilityInterval, ct).ConfigureAwait(false);
            }
        }
    }
}
