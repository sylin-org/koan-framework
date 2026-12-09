using Koan.Core;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Identity.Sqlite.Tests;

/// <summary>A Koan host on a SQLite file; shared by the Contract specs and the Saturation project that links this file.</summary>
internal static class RoleSqliteHost
{
    /// <summary>A host on a SQLite file. <paramref name="fast"/> pools connections and syncs at checkpoints rather than
    /// every commit, for the specs that write thousands of rows; <see cref="Delete"/> clears the pool first.
    /// <paramref name="declare"/> runs while the host composes, the only window in which a role handler is accepted.</summary>
    internal static Task<IntegrationHost> Start(string path, bool fast = false, Dictionary<string, string?>? settings = null, Action? declare = null)
    {
        var all = new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={path};Pooling={fast}",
        };
        if (fast) all["Koan:Data:Sqlite:Synchronous"] = nameof(Koan.Data.Connector.Sqlite.SqliteSynchronous.Normal);
        foreach (var (key, value) in settings ?? []) all[key] = value;
        return KoanIntegrationHost.Configure().WithSettings(all).ConfigureServices(services =>
        {
            if (declare is null) services.AddKoan(); else services.AddKoan(declare);
        }).Start();
    }

    internal static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
            if (File.Exists(file)) File.Delete(file);
    }
}
