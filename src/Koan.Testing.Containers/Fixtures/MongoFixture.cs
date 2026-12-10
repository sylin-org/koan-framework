using System.Collections.Generic;
using System.Threading.Tasks;
using Testcontainers.MongoDb;

namespace Koan.Testing.Containers;

/// <summary>
/// ARCH-0091 Mongo container fixture. Starts the official <see cref="MongoDbContainer"/> module and
/// hands its connection string + a fixed database to the Koan data layer. Per-test partitions
/// (collection-prefix isolation) replace the old per-run database, so a single <c>koan</c> database is
/// shared across the assembly's specs. Wire-shape specs build their own driver client from
/// <see cref="KoanContainerFixture.ConnectionString"/> + <see cref="Database"/>.
/// </summary>
public sealed class MongoFixture : KoanContainerFixture
{
    /// <summary>
    /// The MongoDB image every Mongo-backed spec runs against. MongoDB 8.3.0 to 8.3.8 exit at start on Linux kernel
    /// 6.19 and newer, and releases before 8.3.16 do so on Ubuntu's 7.0 kernels, so the pin stays at or above 8.3.16.
    /// </summary>
    public const string Image = "mongo:8.3.18";

    private MongoDbContainer? _container;

    public override string Engine => "mongo";
    protected override string Adapter => "mongo";

    /// <summary>The shared Mongo database every spec in the assembly targets.</summary>
    public string Database => "koan";

    protected override async Task<string> StartContainer()
    {
        _container = new MongoDbBuilder(Image).Build();
        await _container.StartAsync().ConfigureAwait(false);
        return _container.GetConnectionString();
    }

    protected override ValueTask StopContainer()
        => _container is null ? ValueTask.CompletedTask : _container.DisposeAsync();

    protected override IEnumerable<KeyValuePair<string, string?>> ExtraSettings(string connectionString) => new[]
    {
        new KeyValuePair<string, string?>("Koan:Data:Sources:Default:Database", Database),
        new KeyValuePair<string, string?>("Koan:Data:Mongo:ConnectionString", connectionString),
        new KeyValuePair<string, string?>("Koan:Data:Mongo:Database", Database),
    };
}
