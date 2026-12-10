using System.Collections.Generic;
using System.IO;
using Koan.Core;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Koan.Testing.Shared;

namespace Koan.Jobs.Adapter.Sqlite.Tests.Specs;

/// <summary>
/// DATA-0183 trap 2 (failure F0d): with SQLite referenced the durable ledger is elected, and when background workers
/// are active it needs a writable store. An <c>Access=ReadOnly</c> default source refuses startup with a correction
/// instead of failing every submission, while read-only hosts with workers disabled start cleanly.
/// </summary>
public sealed class JobsReadOnlyStartupSpec
{
    [Fact]
    public async Task A_read_only_ledger_source_refuses_startup()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-jobs-readonly-{Guid.NewGuid():n}.db");
        try
        {
            // The store exists and holds the ledger tables, as a reporting host's database would.
            await using (await Configure(dbPath, "ReadWrite", enableWorker: false).Start(TestContext.Current.CancellationToken)) { }

            var start = async () =>
            {
                await using var host = await Configure(dbPath, "ReadOnly", enableWorker: true)
                    .Start(TestContext.Current.CancellationToken);
            };

            await start.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage($"{StoragePolicyCodes.JobsReadOnly}: Koan Jobs keeps its durable ledger (JobRecord) on source 'Default', " +
                             "which is Access=ReadOnly. Give source 'Default' Access=ReadWrite*");
        }
        finally
        {
            TryDelete(dbPath);
        }
    }

    [Fact]
    public async Task A_read_only_ledger_source_starts_when_worker_is_disabled()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-jobs-readonly-noworker-{Guid.NewGuid():n}.db");
        try
        {
            await using (await Configure(dbPath, "ReadWrite", enableWorker: false).Start(TestContext.Current.CancellationToken)) { }

            await using var host = await Configure(dbPath, "ReadOnly", enableWorker: false)
                .Start(TestContext.Current.CancellationToken);

            host.Services.GetRequiredService<IJobLedger>().GetType().Name.Should().Be("RoutingJobLedger");
        }
        finally
        {
            TryDelete(dbPath);
        }
    }

    [Fact]
    public async Task A_writable_ledger_source_starts()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-jobs-readwrite-{Guid.NewGuid():n}.db");
        try
        {
            await using var host = await Configure(dbPath, "ReadWrite", enableWorker: false)
                .Start(TestContext.Current.CancellationToken);

            host.Services.GetRequiredService<IJobLedger>().GetType().Name.Should().Be("RoutingJobLedger",
                "SQLite elects the durable ledger, so the startup check ran and admitted the source");
        }
        finally
        {
            TryDelete(dbPath);
        }
    }

    private static KoanIntegrationHost.Builder Configure(string dbPath, string access, bool enableWorker = false)
        => KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={dbPath};Pooling=False",
                ["Koan:Data:Sources:Default:Access"] = access,
                // Isolates the ledger check: the outbox has its own read-only startup refusal (F0c).
                ["Koan:Data:Outbox:Mode"] = "Disabled",
                // The refusal holds only on a host that runs its workers; a test host holds them by default.
                [KoanTestWorkers.Key] = enableWorker ? "true" : KoanTestWorkers.Off
            })
            .ConfigureServices(services =>
            {
                services.AddKoan();
                services.Configure<JobsOptions>(options => options.EnableWorker = enableWorker);
            });

    private static void TryDelete(string path)
    {
        try { KoanTestFolder.DeleteDatabase(path); } catch { /* best effort */ }
    }
}
