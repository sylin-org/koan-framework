using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Storage.Connector.Local.Infrastructure;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Storage.Connector.Local;

public sealed partial class LocalStorageProvider
{
    /// <summary>
    /// Reconciles every container with <c>names/</c>, its truth (ruling L5): an instance whose blob is missing is removed
    /// and logged once; a blob's count is set to the instances that name it; a blob no instance names, and a temporary
    /// file, are removed, and then the empty directories under <c>names/</c> and <c>blobs/</c>. Whatever changed within
    /// <see cref="LocalStorageOptions.SweepGrace"/> is left to a later sweep, so a write in flight is never taken for
    /// debris.
    /// </summary>
    internal async Task<LocalSweep> Sweep(CancellationToken ct)
    {
        var lost = new List<string>();
        var corrected = 0;
        var removed = 0;
        var pruned = 0;
        if (!Directory.Exists(_route.Path)) return new LocalSweep(lost, corrected, removed, pruned);

        foreach (var root in Directory.EnumerateDirectories(_route.Path))
        {
            ct.ThrowIfCancellationRequested();
            var container = Path.GetFileName(root);
            var named = await Named(container, lost, ct);
            (corrected, removed) = await Blobs(container, named, corrected, removed, ct);
            foreach (var temp in Files(Path.Combine(root, TempDirectory), "*"))
            {
                if (!Settled(temp)) continue;
                Discard(temp);
                removed++;
            }

            pruned += Prune(Path.Combine(root, NamesDirectory)) + Prune(Path.Combine(root, BlobsDirectory));
        }

        return new LocalSweep(lost, corrected, removed, pruned);
    }

    // How many instances name each blob; an instance whose blob is gone is removed, under its key's lock, read again.
    private async Task<Dictionary<string, int>> Named(string container, List<string> lost, CancellationToken ct)
    {
        var named = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var path in InstanceFiles(_route.Combine(container, NamesDirectory), null))
        {
            var instance = await Read(path, LocalJson.Default.LocalInstance, ct);
            if (instance is null) continue;
            if (!File.Exists(BlobPath(container, instance.Sha256, instance.Extension)))
            {
                using (await _keys.Hold(container, instance.Key, ct))
                {
                    instance = await Read(path, LocalJson.Default.LocalInstance, ct);
                    if (instance is not null && !File.Exists(BlobPath(container, instance.Sha256, instance.Extension)))
                    {
                        Remove(path);
                        lost.Add($"{container}/{instance.Key}");
                        _logger.LogWarning(
                            "Local storage removed the object '{Key}' in '{Container}': its bytes ({Sha256}) are gone from the base directory.",
                            instance.Key, container, instance.Sha256);
                        continue;
                    }
                }
            }

            if (instance is not null) named[instance.Sha256] = named.GetValueOrDefault(instance.Sha256) + 1;
        }

        return named;
    }

    // Each settled blob record against the instances counted; then any blob file no record describes.
    private async Task<(int Corrected, int Removed)> Blobs(string container, Dictionary<string, int> named, int corrected, int removed, CancellationToken ct)
    {
        var blobs = _route.Combine(container, BlobsDirectory);
        foreach (var path in Files(blobs, "*" + RecordSuffix))
        {
            if (!Settled(path)) continue;
            var sha = Path.GetFileName(path)[..^RecordSuffix.Length];
            using (await _blobs.Hold(container, sha, ct))
            {
                var record = await Read(path, LocalJson.Default.LocalBlob, ct);
                if (record is null) continue;
                var count = named.GetValueOrDefault(sha);
                if (count == 0 || !File.Exists(BlobPath(container, sha, record.Extension)))
                {
                    Remove(BlobPath(container, sha, record.Extension));
                    Remove(path);
                    removed++;
                }
                else if (record.Instances != count)
                {
                    await Record(container, path, record with { Instances = count }, LocalJson.Default.LocalBlob, ct);
                    corrected++;
                }
            }
        }

        foreach (var path in Files(blobs, "*"))
        {
            var name = Path.GetFileName(path);
            if (name.EndsWith(RecordSuffix, StringComparison.Ordinal) || !Settled(path)) continue;
            var sha = name.Split('.')[0];
            if (File.Exists(BlobRecord(container, sha))) continue;
            Discard(path);
            removed++;
        }

        return (corrected, removed);
    }

    // Empty directories below the root, deepest first, once unchanged for the grace period; one a write just filled or
    // is about to fill is left (a write that loses the race recreates its directory, see Place).
    private int Prune(string root)
    {
        if (!Directory.Exists(root)) return 0;
        var pruned = 0;
        foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                     .OrderByDescending(static path => path.Length).ToList())
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(directory).Any()) continue;
                if (_time.GetUtcNow() - new DateTimeOffset(Directory.GetLastWriteTimeUtc(directory), TimeSpan.Zero) < _options.SweepGrace) continue;
                Directory.Delete(directory);
                pruned++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Filled or removed since it was seen: the next sweep looks again.
            }
        }

        return pruned;
    }

    private static IEnumerable<string> Files(string directory, string pattern)
        => Directory.Exists(directory) ? Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories) : [];

    // Unchanged for the grace period, on the host's clock.
    private bool Settled(string path)
    {
        var changed = File.GetLastWriteTimeUtc(path);
        return _time.GetUtcNow() - new DateTimeOffset(changed, TimeSpan.Zero) >= _options.SweepGrace;
    }

    /// <summary>Provision: the sweep when the node comes up, and on every recheck the worker asks for. An object found
    /// without its bytes shows the node Degraded until a sweep finds none.</summary>
    private sealed class Swept(LocalStorageProvider store) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Provision;
        public int Order => 0;
        public string Id => "storage:local:sweep";

        public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            var sweep = await store.Sweep(ct);
            return sweep.Lost.Count == 0
                ? StepVerdict.Fine
                : StepVerdict.Degraded(AdapterReason.MissingDependency,
                    $"{sweep.Lost.Count} object(s) had lost their bytes and were removed: {string.Join(", ", sweep.Lost.Take(5))}" +
                    (sweep.Lost.Count > 5 ? ", ..." : "") + ".",
                    $"Restore them from a backup if they are needed; the node is ready again after the next sweep finds none " +
                    $"({LocalStorageConstants.Configuration.Section}:{LocalStorageConstants.Configuration.Keys.SweepInterval}).");
        }
    }
}

/// <summary>What one sweep did: the objects it removed for lost bytes (<c>container/key</c>), the counts it corrected,
/// the blobs and temporary files it removed, and the empty directories it pruned.</summary>
internal sealed record LocalSweep(IReadOnlyList<string> Lost, int Corrected, int Removed, int Pruned);

/// <summary>
/// Rechecks the Local store's node every <see cref="LocalStorageOptions.SweepInterval"/> on the host's clock, so its
/// sweep step runs again (ruling L5). It waits for nothing else and does nothing while no profile elects the store.
/// </summary>
internal sealed class LocalSweeper(AdapterGraph graph, IOptions<LocalStorageOptions> options, TimeProvider time)
    : AdapterWorker(time, TimeSpan.FromSeconds(5))
{
    protected override async Task Work(CancellationToken stopping)
    {
        var interval = options.Value.SweepInterval;
        if (interval <= TimeSpan.Zero) return;
        var id = $"storage:{LocalStorageConstants.ProviderName}";
        while (!stopping.IsCancellationRequested)
        {
            await Task.Delay(interval, Time, stopping);
            if (graph.TryGetNode(id, out var node)) await node.Recheck(stopping);
        }
    }
}
