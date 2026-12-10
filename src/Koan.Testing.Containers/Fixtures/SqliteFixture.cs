using System;
using System.IO;
using System.Threading.Tasks;

namespace Koan.Testing.Containers;

/// <summary>
/// ARCH-0091 dockerless fixture for the SQLite relational adapter. No container — a unique temp-file
/// database is created once per assembly (<c>Data Source=...</c>) and deleted on dispose; specs isolate
/// via per-test partitions on the shared file (the same one-store-per-assembly + partition-isolation
/// model the container fixtures use). Mirrors the legacy <c>SqliteConnectorFixture</c> config.
/// </summary>
public sealed class SqliteFixture : KoanContainerFixture
{
    private string? _dbPath;

    public override string Engine => "sqlite";
    protected override string Adapter => "sqlite";

    /// <summary>The temp-file SQLite database path (created on start, deleted on dispose).</summary>
    public string DatabasePath => _dbPath ?? throw new InvalidOperationException("Fixture not initialized.");

    protected override Task<string> StartContainer()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-{Guid.CreateVersion7():n}.db");
        return Task.FromResult($"Data Source={_dbPath}");
    }

    protected override ValueTask StopContainer()
    {
        if (_dbPath is not null)
        {
            // SQLite keeps its write-ahead log and shared memory next to the file; sweep all of them.
            foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
            {
                var path = _dbPath + suffix;
                if (File.Exists(path)) File.Delete(path);
            }
        }
        return ValueTask.CompletedTask;
    }
}
