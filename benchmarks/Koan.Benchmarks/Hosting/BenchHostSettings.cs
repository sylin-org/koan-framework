using Koan.Benchmarks.Harness;
using Microsoft.Data.Sqlite;

namespace Koan.Benchmarks.Hosting;

/// <summary>
/// The configuration every host of a scenario shares: the default data source, quiet logging, no background
/// services, and a content root inside the scenario's own workspace.
/// </summary>
internal sealed record BenchHostSettings(string ContentRoot, string DataAdapter, string ConnectionString)
{
    private const string SqliteAdapter = "sqlite";
    private const string InMemoryAdapter = "inmemory";

    /// <summary>A SQLite database file in <paramref name="workspace"/>; the raw baseline opens the same connection string.</summary>
    public static BenchHostSettings Sqlite(string workspace, string databaseName)
    {
        var connection = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(workspace, databaseName),
            Mode = SqliteOpenMode.ReadWriteCreate,
        };
        return new BenchHostSettings(Path.Combine(workspace, "content"), SqliteAdapter, connection.ToString());
    }

    /// <summary>The in-process data floor, used where the measured store is not relational (the vector space).</summary>
    public static BenchHostSettings InMemory(string workspace, string name)
        => new(Path.Combine(workspace, "content"), InMemoryAdapter, $"memory://{name}");

    public IEnumerable<KeyValuePair<string, string?>> ToConfiguration()
    {
        yield return new("Koan:Environment", BenchmarkConstants.HostEnvironment);
        yield return new($"Koan:Data:Sources:{BenchmarkConstants.DefaultSource}:Adapter", DataAdapter);
        yield return new($"Koan:Data:Sources:{BenchmarkConstants.DefaultSource}:ConnectionString", ConnectionString);
        if (string.Equals(DataAdapter, SqliteAdapter, StringComparison.Ordinal))
        {
            yield return new("Koan:Data:Sqlite:ConnectionString", ConnectionString);
            yield return new("Koan:Data:Sqlite:DdlPolicy", "AutoCreate");
        }

        yield return new("Koan:BackgroundServices:Enabled", "false");
        yield return new("Logging:LogLevel:Default", "Warning");
        yield return new("Logging:LogLevel:Microsoft", "Warning");
        yield return new("Logging:LogLevel:Koan", "Warning");
    }
}
