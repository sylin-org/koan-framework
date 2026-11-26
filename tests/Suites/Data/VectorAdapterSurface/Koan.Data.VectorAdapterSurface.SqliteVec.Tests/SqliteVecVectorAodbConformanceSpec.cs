using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.VectorAdapterSurface.TestKit;
using Koan.Testing.Integration;
using Koan.Tenancy;
using Xunit;

namespace Koan.Data.VectorAdapterSurface.SqliteVec.Tests;

/// <summary>Live conformance suite for the stable sqlite-vec reference adapter.</summary>
public sealed class SqliteVecVectorAodbConformanceSpec : VectorAodbConformanceSpecsBase
{
    private string? _root;
    private string? _externalPath;

    protected override bool RejectsZeroVectorForCosine => false;
    protected override VectorSearchAccuracy ExpectedSearchAccuracy => VectorSearchAccuracy.Exact;
    protected override bool ExpectsAtomicBatch => true;
    protected override int WarmPathIterations => 32;
    protected override TimeSpan WarmPathBudget => TimeSpan.FromSeconds(10);

    protected override async Task<(IntegrationHost? host, string? skip)> BootHostAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "koan-sqlitevec-conformance", Guid.NewGuid().ToString("N"));
        _externalPath = Path.Combine(_root, "external-missing.db");
        var database = Path.Combine(_root, "vectors.db");
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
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

        var host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services => services.AddKoan(koan =>
            {
                var shared = koan.Data.Source("VectorConformance");
                shared.Vector<VectorConformanceTenantDoc>(space => Space(space, "tenant"));
                shared.Vector<VectorConformancePartitionDoc>(space => Space(space, "partition"));
                koan.Data.Source("VectorReadOnly").Vector<SqliteVecReadOnlyDoc>(space => Space(space, "readonly"));
                koan.Data.Source("VectorExternal").Vector<SqliteVecExternalDoc>(space => Space(space, "external"));
                koan.Data.Source(SourceA).Vector<VectorConformanceShardedDoc>(space => Space(space, "sharded"));
                koan.Data.Source(SourceB).Vector<VectorConformanceShardedDoc>(space => Space(space, "sharded"));
            }))
            .StartAsync()
            .ConfigureAwait(false);
        return (host, null);
    }

    protected override async ValueTask DisposeBackendAsync()
    {
        if (_root is not null && Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        await ValueTask.CompletedTask;
    }

    protected override async Task ProveV20SourcePoliciesAsync()
    {
        await AssertReadOnlySourcePolicyAsync<SqliteVecReadOnlyDoc>();
        await AssertExternalSourcePolicyAsync<SqliteVecExternalDoc>();
        Assert.False(File.Exists(_externalPath), "an External read or rejected ensure must not create its source");
    }
}

[HostScoped]
public sealed class SqliteVecReadOnlyDoc : Koan.Data.Core.Model.Entity;

[HostScoped]
public sealed class SqliteVecExternalDoc : Koan.Data.Core.Model.Entity;
