using Koan.Core;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Tests.Specs.Columns;

/// <summary>
/// DATA-0183 failure F0c (trap 2): when the default source is SQLite (<c>IHeldTransactionProvider</c>) with
/// <c>Access=ReadOnly</c> and <c>Koan:Data:Outbox:Mode=Auto</c>, host startup refuses with
/// <see cref="StoragePolicyCodes.OutboxReadOnly"/>; setting <c>Koan:Data:Outbox:Mode=Disabled</c> starts cleanly.
/// </summary>
public sealed class SqliteOutboxReadOnlyStartupSpec
{
    [Fact]
    public async Task ReadOnly_default_source_with_auto_outbox_refuses_startup_and_disabled_outbox_starts()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-sqlite-outbox-ro-{Guid.CreateVersion7():n}.db");
        try
        {
            // Ensure the SQLite file exists (as an existing read-only database would).
            await using (var init = Configure(dbPath, DataSourceAccess.ReadWrite, outboxMode: "Disabled")
                .Build())
            {
                await init.Start(TestContext.Current.CancellationToken);
            }

            var startAuto = async () =>
            {
                await using var host = await Configure(dbPath, DataSourceAccess.ReadOnly, outboxMode: "Auto")
                    .Start(TestContext.Current.CancellationToken);
            };

            await startAuto.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage($"{StoragePolicyCodes.OutboxReadOnly}:*KoanOutboxEntry*'Default'*Access=ReadOnly*Koan:Data:Outbox:Mode=Disabled*");

            await using var disabledHost = await Configure(dbPath, DataSourceAccess.ReadOnly, outboxMode: "Disabled")
                .Start(TestContext.Current.CancellationToken);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            KoanTestFolder.DeleteDatabase(dbPath);
        }
    }

    private static KoanIntegrationHost.Builder Configure(string dbPath, DataSourceAccess access, string outboxMode) =>
        KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={dbPath};Pooling=False",
                ["Koan:Data:Sources:Default:Access"] = access.ToString(),
                ["Koan:Data:Outbox:Mode"] = outboxMode
            })
            .ConfigureServices(services => services.AddKoan());
}
