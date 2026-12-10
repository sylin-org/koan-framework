using Koan.Data.Abstractions.Naming;
using Koan.Data.Connector.Sqlite;
using Koan.Data.Core.Naming;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Connector.SqliteVec;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.SqliteVec.Tests;

/// <summary>Live conformance suite for the sqlite-vec adapter.</summary>
public sealed class SqliteVecConformance(SqliteVecTestFactory fixture, ITestOutputHelper output)
    : VectorConformance<SqliteVecTestFactory>(fixture, output), IClassFixture<SqliteVecTestFactory>
{
    private string? _root;
    private string? _externalPath;

    protected override VectorSearchAccuracy ExpectedSearchAccuracy => VectorSearchAccuracy.Exact;
    protected override int? ExpectedCandidatesConsidered => 2;
    protected override bool ExpectsAtomicBatch => true;
    protected override int WarmPathIterations => 32;
    protected override TimeSpan WarmPathBudget => TimeSpan.FromSeconds(10);
    protected override bool HasReadOnlySource => true;
    protected override bool HasExternalSource => true;

    protected override IReadOnlyDictionary<string, string?> SettingsForBoot()
    {
        _root ??= Path.Combine(Path.GetTempPath(), "koan-sqlitevec-conformance-" + Guid.NewGuid().ToString("N"));
        _externalPath ??= Path.Combine(_root, "external-missing.db");
        var database = Path.Combine(_root, "vectors.db");

        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Tenancy:Posture"] = "Closed",
            ["Koan:Data:Sources:VectorConformance:Adapter"] = "sqlitevec",
            ["Koan:Data:Sources:VectorConformance:SqliteVec:ConnectionString"] = $"Data Source={database};Pooling=False",
            [$"Koan:Data:Sources:{SourceA}:Adapter"] = "sqlitevec",
            [$"Koan:Data:Sources:{SourceA}:SqliteVec:ConnectionString"] = $"Data Source={database};Pooling=False",
            [$"Koan:Data:Sources:{SourceB}:Adapter"] = "sqlitevec",
            [$"Koan:Data:Sources:{SourceB}:SqliteVec:ConnectionString"] = $"Data Source={database};Pooling=False",
            ["Koan:Data:Sources:VectorReadOnly:Adapter"] = "sqlitevec",
            ["Koan:Data:Sources:VectorReadOnly:Access"] = "ReadOnly",
            ["Koan:Data:Sources:VectorReadOnly:SqliteVec:ConnectionString"] = $"Data Source={database};Pooling=False",
            ["Koan:Data:Sources:VectorExternal:Adapter"] = "sqlitevec",
            ["Koan:Data:Sources:VectorExternal:StorageLifecycle"] = "External",
            ["Koan:Data:Sources:VectorExternal:SqliteVec:ConnectionString"] = $"Data Source={_externalPath};Pooling=False"
        };
    }

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
        => host.WithSettings(SettingsForBoot());

    protected override void PointUnreachable(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var unreachableCs = $"Data Source={Path.Combine(UnreachableAnchorFile(), $"p-{port}.db")};Pooling=False";
        host.WithSettings(new Dictionary<string, string?>
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Data:SqliteVec:ConnectionString"] = unreachableCs,
            ["Koan:Data:Sources:VectorConformance:Adapter"] = "sqlitevec",
            ["Koan:Data:Sources:VectorConformance:SqliteVec:ConnectionString"] = unreachableCs,
        });
    }

    private string? _anchorRoot;

    private string UnreachableAnchorFile()
    {
        var dir = _anchorRoot ??= Path.Combine(Path.GetTempPath(), "koan-aodb-conf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var anchor = Path.Combine(dir, "sqlitevec-unreachable-anchor.txt");
        if (!File.Exists(anchor)) File.WriteAllText(anchor, "anchor");
        return anchor;
    }

    protected override async ValueTask DisposeBackend()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (_root is not null && Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        if (_anchorRoot is not null && Directory.Exists(_anchorRoot)) Directory.Delete(_anchorRoot, recursive: true);
        await ValueTask.CompletedTask;
    }

    protected override async Task ProveV20SourcePolicies()
    {
        await AssertReadOnlySourcePolicy<VectorConformanceReadOnlyDoc>();
        await AssertExternalSourcePolicy<VectorConformanceExternalDoc>();
        Assert.False(File.Exists(_externalPath), "an External read or rejected ensure must not create its source");
    }

    protected override async Task AssertDisposedRepositoryThrows()
    {
        var factory = Host!.Services.GetRequiredService<SqliteVecAdapterFactory>();
        var plan = new VectorSpacePlan("disposed", "disposed", 8, VectorMetric.Cosine, VectorVisibility.Session);
        var connector = new SqliteConnector(NullLogger<SqliteConnector>.Instance, Options.Create(new SqliteOptions()));
        using var services = new ServiceCollection()
            .AddSingleton(connector)
            .AddSingleton(Host.Services.GetRequiredService<SqliteProvider>())
            .BuildServiceProvider();
        var store = factory.CreateStore<VectorConformancePartitionDoc, string>(services, null!, plan);
        var container = StorageNameGenerator.Compose(
            typeof(VectorConformancePartitionDoc),
            null,
            factory.GetNamingCapability(Host.Services),
            ((INamingProvider)factory).Names,
            "disposed",
            Host.Services);
        await connector.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => store.Write(
            new VectorWriteBatch([new VectorWriteItem(new StorageId("x", "x"), Point(1), null)]),
            new VectorSpace(container, plan, string.Empty),
            default));
    }
}
