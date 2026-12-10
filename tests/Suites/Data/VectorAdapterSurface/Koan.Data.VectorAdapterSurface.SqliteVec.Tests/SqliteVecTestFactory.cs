using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.VectorAdapterSurface.TestKit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.VectorAdapterSurface.SqliteVec.Tests;

/// <summary>
/// One sqlite-vec store and host per spec class (a class fixture): a class resets and restarts only its own. It is not a
/// host fixture: the conformance class runs inside the host it boots, and the reference cases bind this one themselves.
/// </summary>
public sealed class SqliteVecTestFactory : IVectorAdapterTestFactory
{
    private IHost? _host;
    private string? _root;

    public bool IsAvailable => true;
    public string? UnavailableReason => null;
    public int EmbeddingDimension => 8;

    public IServiceProvider Services
    {
        get
        {
            _host ??= BuildHost();
            return _host.Services;
        }
    }

    public ValueTask InitializeAsync()
    {
        _ = Services;
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await ResetStore().ConfigureAwait(false);

    public async Task Reset(CancellationToken ct = default)
    {
        await ResetStore(ct).ConfigureAwait(false);
        Koan.Core.Hosting.App.AppHost.Bind(Services);
    }

    public async Task RestartPreservingStore(CancellationToken ct = default)
    {
        await StopHost(ct).ConfigureAwait(false);
        Koan.Core.Hosting.App.AppHost.Bind(Services);
    }

    private IHost BuildHost()
    {
        _root ??= Path.Combine(Path.GetTempPath(), "koan-sqlitevec-tests-" + Guid.NewGuid().ToString("N"));
        var connection = $"Data Source={Path.Combine(_root, "vectors.db")};Pooling=False";
        var host = Host.CreateDefaultBuilder()
            .UseEnvironment(Environments.Development)
            .ConfigureAppConfiguration(builder => builder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Environment"] = "Development",
                ["Koan:Tenancy:Posture"] = "Open",
                // A host built directly runs no background workers unless a spec asks for them.
                ["Koan:BackgroundServices:Enabled"] = "false",
                ["Koan:Data:Sources:VectorTests:Adapter"] = "sqlitevec",
                ["Koan:Data:Sources:VectorTests:SqliteVec:ConnectionString"] = connection
            }))
            .ConfigureServices(services => services.AddKoan(koan =>
            {
                var source = koan.Data.Source("VectorTests");
                source.Vector<TodoVector>(space => Space(space, "todos", VectorMetric.Cosine));
                source.Vector<SqliteVecEuclideanDoc>(space => Space(space, "euclidean", VectorMetric.Euclidean));
                source.Vector<SqliteVecDotProductDoc>(space => Space(space, "dot", VectorMetric.DotProduct));
                source.Vector<SqliteVecDurableDoc>(space => Space(space, "durable", VectorMetric.Cosine));
                source.Vector<SqliteVecMetadataDoc>(space => Space(space, "metadata", VectorMetric.Cosine));
            }))
            .Build();
        host.Start();
        return host;
    }

    private async ValueTask ResetStore(CancellationToken ct = default)
    {
        await StopHost(ct).ConfigureAwait(false);
        if (_root is not null && Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
            _root = null;
        }
    }

    private async ValueTask StopHost(CancellationToken ct)
    {
        if (_host is null) return;
        await _host.StopAsync(ct).ConfigureAwait(false);
        _host.Dispose();
        _host = null;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private void Space<TEntity>(VectorSpaceBuilder<TEntity> space, string name, VectorMetric metric)
        where TEntity : class, Koan.Data.Abstractions.IEntity<string> => space
        .Name(name)
        .Dimensions(EmbeddingDimension)
        .Metric(metric)
        .Visibility(VectorVisibility.Session);
}
