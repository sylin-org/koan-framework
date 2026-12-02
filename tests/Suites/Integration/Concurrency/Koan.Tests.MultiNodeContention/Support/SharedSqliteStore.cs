using Koan.Core;
using Koan.Jobs;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.MultiNodeContention.Support;

/// <summary>
/// One SQLite database file in a fresh temporary directory, shared by every replica of a spec. Connections are not
/// pooled, so no two replicas share a physical connection: each behaves as a separate process would.
/// </summary>
internal sealed class SharedSqliteStore : IDisposable
{
    private const string RootFolder = "Koan-MultiNodeContention";
    private const string FileName = "replicas.sqlite";

    private SharedSqliteStore(string root)
    {
        Root = root;
        FilePath = Path.Combine(root, FileName);
    }

    public string Root { get; }

    public string FilePath { get; }

    public string ConnectionString => $"Data Source={FilePath};Pooling=False";

    public static SharedSqliteStore Create()
    {
        var root = Path.Combine(Path.GetTempPath(), RootFolder, Guid.CreateVersion7().ToString("n"));
        Directory.CreateDirectory(root);
        return new SharedSqliteStore(root);
    }

    /// <summary>The configuration every replica boots with: the default source is this file, in WAL mode.</summary>
    public Dictionary<string, string?> Settings() => new(StringComparer.Ordinal)
    {
        [ReplicaSettings.Environment] = ReplicaSettings.TestEnvironment,
        [ReplicaSettings.DefaultAdapter] = ReplicaSettings.SqliteAdapter,
        [ReplicaSettings.DefaultConnectionString] = ConnectionString,
        [ReplicaSettings.JournalMode] = ReplicaSettings.WalJournal,
        [ReplicaSettings.Synchronous] = ReplicaSettings.NormalSynchronous,
    };

    /// <summary>A replica: an <c>AddKoan()</c> host of its own over this file, with optional spec registrations.</summary>
    public KoanIntegrationHost.Builder Replica(Action<IServiceCollection>? configure = null)
        => KoanIntegrationHost.Configure()
            .WithSettings(Settings())
            .ConfigureServices(services =>
            {
                services.AddKoan();
                DriveJobsExplicitly(services);
                configure?.Invoke(services);
            });

    /// <summary>
    /// Every replica references Koan.Jobs (the <c>.Enqueue&lt;TJob&gt;</c> spec needs it), but no replica runs the Jobs
    /// background worker: its poll, wake probe and roster heartbeat would add a second, uncontrolled source of SQLite
    /// contention to specs that prove something else. A spec that runs jobs drives them through <c>JobsTestDriver</c>.
    /// </summary>
    public static void DriveJobsExplicitly(IServiceCollection services)
        => services.Configure<JobsOptions>(options => options.EnableWorker = false);

    /// <summary>The journal mode the file itself reports, read on a connection that cannot change it.</summary>
    public string JournalMode()
    {
        using var connection = new SqliteConnection($"Data Source={FilePath};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode";
        return command.ExecuteScalar() as string ?? "";
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a file the OS still holds is left in the temp directory.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort, as above.
        }
    }
}

internal static class ReplicaSettings
{
    public const int ReplicaCount = 4;

    public const string Environment = "Koan:Environment";
    public const string TestEnvironment = "Test";
    public const string DefaultAdapter = "Koan:Data:Sources:Default:Adapter";
    public const string DefaultConnectionString = "Koan:Data:Sources:Default:ConnectionString";
    public const string JournalMode = "Koan:Data:Sqlite:JournalMode";
    public const string Synchronous = "Koan:Data:Sqlite:Synchronous";
    public const string SqliteAdapter = "sqlite";
    public const string WalJournal = "Wal";
    public const string NormalSynchronous = "Normal";

    private const string ReplicaPrefix = "replica-";

    public static string ReplicaName(int ordinal) => ReplicaPrefix + ordinal.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
