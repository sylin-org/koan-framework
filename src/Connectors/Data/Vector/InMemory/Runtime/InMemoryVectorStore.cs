using System.Numerics.Tensors;
using Koan.Data.Abstractions;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;

namespace Koan.Data.Vector.Connector.InMemory.Runtime;

internal sealed class InMemoryVectorSpaces(InMemoryVectorOptions options) : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, SpaceBucket> _spaces = new(StringComparer.Ordinal);
    private bool _disposed;

    public int MaxPointsPerSpace => options.MaxPointsPerSpace;

    public SpaceBucket GetOrCreate(VectorSpace space)
    {
        var key = KeyOf(space);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_spaces.TryGetValue(key, out var bucket)) return bucket;
            if (_spaces.Count >= options.MaxSpaces)
                throw new InvalidOperationException(
                    $"InMemory Vector reached its configured limit of {options.MaxSpaces} physical spaces. " +
                    "Reduce source/partition spaces or increase Koan:Data:Vector:InMemory:MaxSpaces.");
            bucket = new SpaceBucket(space.Plan);
            _spaces.Add(key, bucket);
            return bucket;
        }
    }

    public SpaceBucket? TryGet(VectorSpace space)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _spaces.GetValueOrDefault(KeyOf(space));
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _spaces.Clear();
        }
    }

    private static string KeyOf(VectorSpace space) =>
        string.Concat(space.Container.Value, "\u001f", space.Plan.Name);

    internal sealed class SpaceBucket(VectorSpacePlan plan)
    {
        public object Gate { get; } = new();
        public VectorSpacePlan Plan { get; } = plan;
        public Dictionary<string, StoredEntry> Points { get; } = new(StringComparer.Ordinal);
    }

    internal sealed record StoredEntry(
        StorageId Id,
        string ScopeIdentity,
        float[] Embedding,
        DataObject? Metadata);
}

internal sealed class InMemoryVectorStore<TKey>(InMemoryVectorSpaces spaces) :
    IVectorStore<TKey>,
    IVectorSpaceShape
    where TKey : notnull
{
    public double ToCanonical(VectorMetric metric, double nativeScore) => nativeScore;

    public Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var bucket = spaces.GetOrCreate(space);
        var outcomes = new WriteOutcome[batch.Items.Count];
        lock (bucket.Gate)
        {
            var newKeys = batch.Items.Select(item => item.Id.Value).Distinct(StringComparer.Ordinal)
                .Count(key => !bucket.Points.ContainsKey(key));
            if (bucket.Points.Count + newKeys > spaces.MaxPointsPerSpace)
                throw new InvalidOperationException(
                    $"InMemory Vector space reached its configured limit of {spaces.MaxPointsPerSpace} points. " +
                    "Delete points, use another source/partition, or increase Koan:Data:Vector:InMemory:MaxPointsPerSpace.");

            for (var i = 0; i < batch.Items.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var item = batch.Items[i];
                var exists = bucket.Points.ContainsKey(item.Id.Value);
                bucket.Points[item.Id.Value] = new InMemoryVectorSpaces.StoredEntry(
                    item.Id,
                    space.ScopeIdentity,
                    item.Embedding.ToArray(),
                    VectorMetadata.Clone(item.Metadata));
                outcomes[i] = exists ? WriteOutcome.Updated : WriteOutcome.Inserted;
            }
        }

        return Task.FromResult<IReadOnlyList<WriteOutcome>?>(outcomes);
    }

    public Task<IReadOnlyList<StoredVector?>> Read(
        IReadOnlyList<StorageId> ids,
        VectorSpace space,
        bool withEmbedding,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var bucket = spaces.GetOrCreate(space);
        var result = new StoredVector?[ids.Count];
        lock (bucket.Gate)
        {
            for (var i = 0; i < ids.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (bucket.Points.TryGetValue(ids[i].Value, out var entry) &&
                    string.Equals(entry.ScopeIdentity, space.ScopeIdentity, StringComparison.Ordinal))
                {
                    result[i] = new StoredVector(
                        entry.Id,
                        withEmbedding ? new ReadOnlyMemory<float>(entry.Embedding.ToArray()) : ReadOnlyMemory<float>.Empty,
                        VectorMetadata.Clone(entry.Metadata));
                }
            }
        }

        return Task.FromResult<IReadOnlyList<StoredVector?>>(result);
    }

    public Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var bucket = spaces.GetOrCreate(space);
        var removed = new bool[ids.Count];
        lock (bucket.Gate)
        {
            for (var i = 0; i < ids.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (bucket.Points.TryGetValue(ids[i].Value, out var entry) &&
                    string.Equals(entry.ScopeIdentity, space.ScopeIdentity, StringComparison.Ordinal))
                {
                    removed[i] = bucket.Points.Remove(ids[i].Value);
                }
            }
        }

        return Task.FromResult<IReadOnlyList<bool>>(removed);
    }

    public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        var bucket = spaces.GetOrCreate(space);
        InMemoryVectorSpaces.StoredEntry[] snapshot;
        lock (bucket.Gate)
        {
            snapshot = bucket.Points.Values
                .Where(entry => string.Equals(entry.ScopeIdentity, space.ScopeIdentity, StringComparison.Ordinal))
                .ToArray();
        }

        var scored = new List<(InMemoryVectorSpaces.StoredEntry Entry, double Score)>(snapshot.Length);
        var query = request.Embedding.Span;
        for (var i = 0; i < snapshot.Length; i++)
        {
            if ((i & 63) == 0) ct.ThrowIfCancellationRequested();
            var entry = snapshot[i];
            var score = space.Plan.Metric switch
            {
                VectorMetric.Cosine => TensorPrimitives.CosineSimilarity(query, entry.Embedding),
                VectorMetric.Euclidean => EuclideanDistance(query, entry.Embedding),
                VectorMetric.DotProduct => TensorPrimitives.Dot(query, entry.Embedding),
                _ => throw new InvalidOperationException($"Unsupported Vector metric '{space.Plan.Metric}'.")
            };
            scored.Add((entry, score));
        }

        var ascending = space.Plan.Metric == VectorMetric.Euclidean;
        scored.Sort((left, right) =>
        {
            var cmp = ascending ? left.Score.CompareTo(right.Score) : right.Score.CompareTo(left.Score);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(left.Entry.Id.Value, right.Entry.Id.Value);
        });

        var count = Math.Min(request.Candidates, scored.Count);
        var hits = new NativeHit[count];
        for (var i = 0; i < count; i++)
        {
            var (entry, score) = scored[i];
            hits[i] = new NativeHit(entry.Id, score, VectorMetadata.Clone(entry.Metadata));
        }

        return Task.FromResult<IReadOnlyList<NativeHit>>(hits);
    }

    public Task<long?> Clear(VectorSpace space, CancellationToken ct)
    {
        var bucket = spaces.GetOrCreate(space);
        long cleared = 0;
        lock (bucket.Gate)
        {
            var keys = bucket.Points
                .Where(kv => string.Equals(kv.Value.ScopeIdentity, space.ScopeIdentity, StringComparison.Ordinal))
                .Select(static kv => kv.Key)
                .ToArray();
            foreach (var key in keys)
            {
                ct.ThrowIfCancellationRequested();
                if (bucket.Points.Remove(key)) cleared++;
            }
        }

        return Task.FromResult<long?>(cleared);
    }

    public Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var bucket = spaces.TryGet(space);
        return Task.FromResult(bucket is null ? null : new NativeShape(bucket.Plan.Dimensions, bucket.Plan.Metric));
    }

    public Task Create(VectorSpace space, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        _ = spaces.GetOrCreate(space);
        return Task.CompletedTask;
    }

    public IReadOnlyList<ShapeMismatch> Compare(VectorSpace space, NativeShape found)
    {
        var mismatches = new List<ShapeMismatch>();
        if (found.Dimensions != space.Plan.Dimensions)
            mismatches.Add(new ShapeMismatch("Dimensions", space.Plan.Dimensions.ToString(), found.Dimensions.ToString()));
        if (found.Metric != space.Plan.Metric)
            mismatches.Add(new ShapeMismatch("Metric", space.Plan.Metric.ToString(), found.Metric?.ToString() ?? found.RawMetric ?? "unknown"));
        return mismatches;
    }

    private static double EuclideanDistance(ReadOnlySpan<float> left, ReadOnlySpan<float> right)
    {
        double sum = 0d;
        for (var i = 0; i < left.Length; i++)
        {
            var delta = (double)left[i] - right[i];
            sum += delta * delta;
        }
        return Math.Sqrt(sum);
    }
}
