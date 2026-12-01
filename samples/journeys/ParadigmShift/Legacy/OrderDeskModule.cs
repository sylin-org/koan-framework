using Koan.Core;
using Koan.Core.Ordering;
using Koan.Data.Core.Initialization;

namespace ParadigmShift.Legacy;

/// <summary>
/// Makes the demo self-contained: before Data makes its tables ready at boot, let the simulated legacy system install
/// its table in the configured Default database if it is not there yet, so Order binds an existing table on the first
/// run. A relative Data Source resolves against the content root, as Koan's SQLite connector resolves it. Remove this
/// module when pointing at a real legacy database.
/// </summary>
[Before(typeof(KoanDataCoreModule))]
public class OrderDeskModule : KoanModule
{
    public override Task Start(IServiceProvider services, CancellationToken ct)
    {
        var connectionString = services.GetRequiredService<IConfiguration>()["Koan:Data:Sources:Default:ConnectionString"];
        var contentRoot = services.GetRequiredService<IHostEnvironment>().ContentRootPath;
        return string.IsNullOrWhiteSpace(connectionString)
            ? Task.CompletedTask
            : LegacyOrderSystem.Install(connectionString, contentRoot, ct);
    }
}
