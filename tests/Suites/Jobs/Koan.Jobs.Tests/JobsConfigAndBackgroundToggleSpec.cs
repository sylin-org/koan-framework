using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Jobs.Tests;

public sealed class ToggleProbeJob : Entity, IKoanJob<ToggleProbeJob>
{
    public static int Executions;

    public string Tag { get; set; } = "";

    public static Task Execute(ToggleProbeJob job, JobContext ctx, CancellationToken ct)
    {
        Interlocked.Increment(ref Executions);
        return Task.CompletedTask;
    }
}

public sealed class JobsConfigAndBackgroundToggleSpec
{
    [Fact]
    public async Task Koan_jobs_section_binds_and_code_configure_layers_on_top()
    {
        await using var host = await KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Jobs:DefaultMaxAttempts"] = "7",
                ["Koan:Jobs:PollInterval"] = "00:00:15",
                ["Koan:Jobs:Enabled"] = "false"
            })
            .ConfigureServices(services =>
            {
                services.AddKoan();
                services.Configure<JobsOptions>(o => o.DefaultMaxAttempts = 9);
            })
            .Start(TestContext.Current.CancellationToken);

        var options = host.Services.GetRequiredService<IOptions<JobsOptions>>().Value;
        options.PollInterval.Should().Be(TimeSpan.FromSeconds(15));
        options.Enabled.Should().BeFalse();
        options.DefaultMaxAttempts.Should().Be(9);
    }

    [Fact]
    public async Task Background_services_disabled_stops_worker_while_coordinator_enqueues()
    {
        Interlocked.Exchange(ref ToggleProbeJob.Executions, 0);

        await using var host = await KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:BackgroundServices:Enabled"] = "false"
            })
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);

        using var _ = host.Enter();
        var coordinator = host.Services.GetRequiredService<IJobCoordinator>();
        coordinator.Should().NotBeNull();

        await new ToggleProbeJob { Tag = "web-only" }.Job.Submit(ct: TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);

        Volatile.Read(ref ToggleProbeJob.Executions).Should().Be(0);
        var ledger = host.Services.GetRequiredService<IJobLedger>();
        var rows = await ledger.Query(
            new JobQuery(WorkType: typeof(ToggleProbeJob).FullName!),
            TestContext.Current.CancellationToken);
        rows.Should().ContainSingle();
        rows[0].Status.Should().Be(JobStatus.Queued);
    }

    [Fact]
    public async Task Explicit_logging_loglevel_configuration_is_not_clobbered_by_defaults()
    {
        await using var host = await KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Logging:LogLevel:Koan"] = "Warning",
                ["Logging:LogLevel:Microsoft"] = "Information"
            })
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);

        var loggerFactory = host.Services.GetRequiredService<ILoggerFactory>();
        var koanLogger = loggerFactory.CreateLogger("Koan.Data.Core.Transactions.TransactionCoordinator");
        koanLogger.IsEnabled(LogLevel.Information).Should().BeFalse();
        koanLogger.IsEnabled(LogLevel.Warning).Should().BeTrue();

        var msLogger = loggerFactory.CreateLogger("Microsoft.AspNetCore.Hosting");
        msLogger.IsEnabled(LogLevel.Information).Should().BeTrue();
    }

    [Fact]
    public async Task Read_only_default_source_boots_when_background_services_disabled_and_refuses_when_enabled()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var readOnlyWebHost = await KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Default:Access"] = "ReadOnly",
                ["Koan:BackgroundServices:Enabled"] = "false"
            })
            .ConfigureServices(services =>
            {
                services.AddSingleton<IJobLedger, DataJobLedger>();
                services.AddKoan();
            })
            .Start(ct);

        readOnlyWebHost.Services.GetRequiredService<IJobLedger>().Should().BeOfType<DataJobLedger>();

        Func<Task> workerBoot = () => KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Default:Access"] = "ReadOnly"
            })
            .WithWorkers()
            .ConfigureServices(services =>
            {
                services.AddSingleton<IJobLedger, DataJobLedger>();
                services.AddKoan();
            })
            .Start(ct);

        (await workerBoot.Should().ThrowAsync<InvalidOperationException>())
            .Which.Message.Should().Contain(StoragePolicyCodes.JobsReadOnly);
    }
}
