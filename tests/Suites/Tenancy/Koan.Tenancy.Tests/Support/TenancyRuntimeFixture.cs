using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Testing.Integration;
using Koan.Tests.Shared;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using Koan.Testing.Shared;

namespace Koan.Tenancy.Tests.Support;

/// <summary>
/// A no-Docker integration host (ARCH-0079) that boots a real <c>AddKoan()</c> with the JSON adapter AND the
/// <c>Koan.Tenancy</c> module referenced — so the tenancy auto-registrar is discovered and the fail-closed
/// guard is wired. Proves tenancy through real reflective discovery, not a fake.
/// </summary>
internal sealed class TenancyRuntimeFixture : IAsyncDisposable
{
    private readonly IntegrationHost _host;
    private readonly string _rootPath;

    private TenancyRuntimeFixture(IntegrationHost host, string rootPath)
    {
        _host = host;
        _rootPath = rootPath;
    }

    public IServiceProvider Services => _host.Services;

    /// <summary>The fixture's SQLite file.</summary>
    public string DatabasePath => Path.Combine(_rootPath, "tenancy.db");

    public static async Task<TenancyRuntimeFixture> Create(
        IReadOnlyDictionary<string, string?>? extraSettings = null,
        string adapter = "sqlite",
        string environment = "Test",
        Action<IServiceCollection>? configureServices = null,
        bool withLocalStorage = false,
        Action? configureDeclarations = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "Koan-Tenancy-" + Guid.CreateVersion7().ToString("n"));
        Directory.CreateDirectory(root);

        // SQLite is the no-Docker adapter that supports row-scoped isolation — tenancy needs
        // an isolating store, so the guard tests AND the AssertNoTenantLeak proof run on it. The non-isolating
        // counter-example is the deliberately non-conformant NonIsolatingFakeAdapter (adapter:"fake-noniso"); since
        // ARCH-0103 made every real KV adapter (JSON included) isolate, the fail-closed safety-net tests use the fake.
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = environment,
            // Some cells deliberately boot a Production host before later per-host fixtures. Relational DDL still
            // reads KoanEnv's process snapshot, so permit schema creation inside this disposable test database.
            ["Koan:AllowMagicInProduction"] = "true",
            ["Koan:Data:Sources:Default:Adapter"] = adapter,
            // Pin Standalone so a Development boot (used to exercise the dev-open posture) never arms the
            // self-orchestration heuristic; the tenancy suite references no orchestration adapter, so this is inert
            // belt-and-suspenders.
            ["Koan:Orchestration:ForceOrchestrationMode"] = "Standalone",
        };
        if (string.Equals(adapter, "sqlite", StringComparison.OrdinalIgnoreCase))
            settings["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={Path.Combine(root, "tenancy.db")}";
        else if (string.Equals(adapter, "json", StringComparison.OrdinalIgnoreCase))
            settings["Koan:Data:Json:DirectoryPath"] = root;
        // "fake-noniso" needs no extra settings — the source Adapter key (above) selects the registered fake factory.

        // The test assembly references Storage + Local for the storage-isolation facts. Their current package-level
        // activation validates and compiles routing for every composed host, so every fixture receives one isolated
        // local profile. Layered Storage activation itself remains owned by PMC-033.
        var storageDir = Path.Combine(root, "storage");
        settings["Koan:Storage:Providers:Local:BasePath"] = storageDir;
        settings["Koan:Storage:DefaultProfile"] = "test";
        settings["Koan:Storage:Profiles:test:Provider"] = "local";
        settings["Koan:Storage:Profiles:test:Container"] = "blobs";

        if (withLocalStorage)
        {
            // STOR-0011: a no-Docker Local storage profile rooted under the per-fixture temp dir, so the storage
            // blob-key tenant-isolation proof runs through a real provider.
            Directory.CreateDirectory(storageDir);
        }

        if (extraSettings is not null)
        {
            foreach (var kv in extraSettings)
                settings[kv.Key] = kv.Value;
        }

        // The per-host IHostEnvironment drives posture and provider safety checks; default "Test" is non-development.
        var builder = KoanIntegrationHost.Configure()
            .WithEnvironment(environment)
            .WithSettings(settings)
            .ConfigureServices(s =>
            {
                s.AddKoan(koan =>
                {
                    var source = koan.Data.Source("Default");
                    source.Vector<VectorTenantIsolationSpec.VecDoc>(space => Space(space, "tenant-vector"));
                    source.Vector<VectorTenantIsolationSpec.ModDoc>(space => Space(space, "moderation-vector"));
                    source.Vector<VectorTenantIsolationSpec.ArchDoc>(space => Space(space, "archive-vector"));
                    configureDeclarations?.Invoke();
                });
                // The deliberately non-isolating fake (inert unless a source names "fake-noniso") — the fail-closed
                // safety-net counter-example now that every real KV adapter announces isolation (ARCH-0103).
                s.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory, NonIsolatingFakeAdapterFactory>();
            });
        if (configureServices is not null)
            builder.ConfigureServices(configureServices);

        IntegrationHost host;
        try
        {
            host = await builder.Start().ConfigureAwait(false);
        }
        catch
        {
            // A host the boot refuses (a guard test expects that) owns no fixture to dispose: its folder goes with it.
            SqliteConnection.ClearAllPools();
            KoanTestFolder.Remove(root);
            throw;
        }

        AppHost.Bind(host.Services);

        return new TenancyRuntimeFixture(host, root);
    }

    private static void Space<TEntity>(VectorSpaceBuilder<TEntity> space, string name)
        where TEntity : class, IEntity<string> => space
        .Name(name)
        .Dimensions(3)
        .Metric(VectorMetric.Cosine)
        .Visibility(VectorVisibility.Session);

    /// <summary>Bind the host and reset the per-type data-config caches so each fixture boot is clean.</summary>
    public void BindHost()
    {
        AppHost.Bind(_host.Services);
    }

    public async ValueTask DisposeAsync()
    {

        await _host.DisposeAsync().ConfigureAwait(false);
        SqliteConnection.ClearAllPools();

        KoanTestFolder.Remove(_rootPath);
    }
}
