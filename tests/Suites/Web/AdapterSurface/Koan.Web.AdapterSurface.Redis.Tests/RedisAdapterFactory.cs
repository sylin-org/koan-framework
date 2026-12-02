using Koan.Web.AdapterSurface.TestKit;
using Koan.Web.AdapterSurface.TestKit.Containers;

namespace Koan.Web.AdapterSurface.Redis.Tests;

public sealed class RedisAdapterFactory : AdapterTestFactoryBase, IAdapterCapabilities
{
    private readonly RedisContainerHelper _redis = new();

    public override bool IsAvailable => _redis.IsAvailable;
    public override string? UnavailableReason => _redis.UnavailableReason;
    bool IAdapterCapabilities.SupportsCrossPartitionTransfer => false;
    protected override string HostEnvironment => "Test";

    protected override async ValueTask StartBackingStore() => await _redis.Initialize();
    protected override async ValueTask StopBackingStore() => await _redis.DisposeAsync();
    public override Task Reset() => _redis.Reset();

    protected override IEnumerable<KeyValuePair<string, string?>> AdapterConfiguration() => new Dictionary<string, string?>
    {
        ["Koan:Environment"] = "Test",
        ["Koan:Data:Sources:Default:Adapter"] = "redis",
        ["Koan:Data:Sources:Default:ConnectionString"] = _redis.ConnectionString,
        ["ConnectionStrings:Redis"] = _redis.ConnectionString,
        ["Koan:BackgroundServices:Enabled"] = "false",
        ["Logging:LogLevel:Default"] = "Warning",
    };
}
