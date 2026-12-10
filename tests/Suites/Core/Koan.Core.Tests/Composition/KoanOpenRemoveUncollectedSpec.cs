using AwesomeAssertions;
using Koan.Core.Composition;
using Koan.Core.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Core.Tests;

/// <summary>
/// ARCH-0155 — "collected and empty" is not "collection failed". A host whose exposure collection failed marks the record failed,
/// and the start check then treats open removals as unknown: Production refuses without the consent key and starts with it.
/// A record never set and never failed is empty, not unknown.
/// </summary>
public sealed class KoanOpenRemoveUncollectedSpec
{
    [Fact]
    public async Task A_production_host_whose_exposure_collection_failed_refuses_without_consent_and_starts_with_it()
    {
        var refused = StartCheck(Environments.Production, consent: false, FailedRecord());
        await ((Func<Task>)(() => refused.StartAsync(CancellationToken.None)))
            .Should().ThrowAsync<InvalidOperationException>()
            .WithMessage($"*{Constants.Configuration.Koan.AllowOpenRemove}*");

        var consented = StartCheck(Environments.Production, consent: true, FailedRecord());
        await consented.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_host_whose_exposure_was_collected_empty_starts_in_production_without_consent()
    {
        var record = new KoanExposureRecord();
        record.Set([]);

        record.Failed.Should().BeFalse();
        await StartCheck(Environments.Production, consent: false, record).StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_failed_exposure_below_production_warns_and_starts()
    {
        await StartCheck(Environments.Development, consent: false, FailedRecord()).StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task A_record_never_set_and_never_failed_starts_in_production_without_consent()
    {
        await StartCheck(Environments.Production, consent: false, new KoanExposureRecord()).StartAsync(CancellationToken.None);
    }

    private static KoanExposureRecord FailedRecord()
    {
        var record = new KoanExposureRecord();
        record.Fail();
        return record;
    }

    private static KoanExposureStartCheck StartCheck(string environment, bool consent, KoanExposureRecord record)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [Constants.Configuration.Koan.AllowOpenRemove] = consent ? "true" : "false"
            })
            .Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(new KoanEnvironment(configuration, new StubEnvironment(environment)));
        return new KoanExposureStartCheck(services.BuildServiceProvider(), record);
    }

    private sealed class StubEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Koan.Core.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
