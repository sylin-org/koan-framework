using Koan.Web.AdapterSurface.TestKit;
using Koan.Web.AdapterSurface.TestKit.Containers;

namespace Koan.Web.AdapterSurface.Postgres.Tests;

public sealed class PostgresAdapterFactory : AdapterTestFactoryBase, IAdapterCapabilities
{
    private readonly PostgresContainerHelper _pg = new();

    public override bool IsAvailable => _pg.IsAvailable;
    public override string? UnavailableReason => _pg.UnavailableReason;
    bool IAdapterCapabilities.SupportsRawQuery => true;

    protected override async ValueTask StartBackingStore() => await _pg.Initialize();
    protected override async ValueTask StopBackingStore() => await _pg.DisposeAsync();
    public override Task Reset() => _pg.Reset();

    protected override IEnumerable<KeyValuePair<string, string?>> AdapterConfiguration() => new Dictionary<string, string?>
    {
        ["Koan:Environment"] = "Development",
        ["Koan:AllowMagicInProduction"] = "true",
        ["Koan:Data:Sources:Default:Adapter"] = "postgres",
        ["Koan:Data:Sources:Default:ConnectionString"] = _pg.ConnectionString,
        ["Koan:Data:Postgres:ConnectionString"] = _pg.ConnectionString,
        ["Koan:Data:Postgres:DdlPolicy"] = "AutoCreate",
        ["Koan:Data:Relational:Materialization:FailOnMismatch"] = "false",
        ["Koan:BackgroundServices:Enabled"] = "false",
        ["Logging:LogLevel:Default"] = "Warning",
    };
}
