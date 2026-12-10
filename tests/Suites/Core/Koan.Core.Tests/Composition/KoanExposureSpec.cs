using AwesomeAssertions;
using Koan.Core.Composition;
using Koan.Core.Diagnostics;
using Koan.Core.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Core.Tests;

/// <summary>ARCH-0155 — what a host exposes is a composition fact: in the facts, in the resolved lock, announced when it is an open removal.</summary>
public sealed class KoanExposureSpec
{
    private static readonly KoanExposure OpenRemove =
        new(KoanExposure.Http, "DELETE /api/orders/{id}", "Order", KoanExposure.RemoveAction, KoanExposure.OpenGate);

    private static readonly KoanExposure GatedRemove =
        new(KoanExposure.Http, "DELETE /api/invoices/{id}", "Invoice", KoanExposure.RemoveAction, "requires role in [admin]");

    [Fact]
    public void An_exposure_the_composition_records_is_a_fact_and_an_ordered_section_of_the_resolved_lock()
    {
        var builder = new KoanCompositionBuilder();
        builder.AddExposure(OpenRemove.Surface, OpenRemove.Address, OpenRemove.Entity, OpenRemove.Action, OpenRemove.Gate);
        builder.AddExposure(KoanExposure.Mcp, "order_remove", "Order", KoanExposure.RemoveAction, KoanExposure.OpenGate);
        builder.AddExposure(GatedRemove.Surface, GatedRemove.Address, GatedRemove.Entity, GatedRemove.Action, GatedRemove.Gate);

        builder.ApplyTo(out _, out _, out _, out _, out var facts);
        builder.Exposure.Should().NotBeNull();
        builder.Exposure!.Select(e => e.Address).Should().Equal("DELETE /api/invoices/{id}", "DELETE /api/orders/{id}", "order_remove");
        facts.Should().Contain(fact => fact.Code == Constants.Diagnostics.Codes.ExposureObserved
            && fact.Summary.Contains("Order remove: open"));

        var lockfile = new KoanLockfile(KoanLockfile.CurrentSchema, new KoanLockApp("App", "2.0", "net10.0"), [], Exposure: builder.Exposure);
        var back = KoanLockfileSerializer.Deserialize(KoanLockfileSerializer.Serialize(lockfile));
        back!.Schema.Should().Be(3);
        back.Exposure.Should().BeEquivalentTo(builder.Exposure);
    }

    [Fact]
    public void A_build_time_lockfile_is_not_drift_against_the_resolved_lock_that_adds_the_exposure()
    {
        var app = new KoanLockApp("App", "2.0", "net10.0");
        var buildTime = new KoanLockfile(KoanLockfile.BuildTimeSchema, app, []);
        var resolved = new KoanLockfile(KoanLockfile.CurrentSchema, app, [], Exposure: [OpenRemove]);

        KoanLockfileComparer.Compare(buildTime, resolved).Status.Should().Be(KoanLockStatus.Ok);
    }

    [Fact]
    public void A_gate_that_changed_between_two_resolved_locks_is_drift()
    {
        var app = new KoanLockApp("App", "2.0", "net10.0");
        var before = new KoanLockfile(KoanLockfile.CurrentSchema, app, [], Exposure: [GatedRemove]);
        var after = new KoanLockfile(KoanLockfile.CurrentSchema, app, [], Exposure: [GatedRemove with { Gate = KoanExposure.OpenGate }, OpenRemove]);

        var drift = KoanLockfileComparer.Compare(before, after);

        drift.Status.Should().Be(KoanLockStatus.Drift);
        drift.DriftKeys.Should().Contain($"+{OpenRemove.Line}")
            .And.Contain("http DELETE /api/invoices/{id} remove@open");
    }

    [Fact]
    public void A_checked_in_exposure_file_that_no_longer_matches_is_reported_as_drift_and_one_that_matches_as_ok()
    {
        var path = Path.Combine(Path.GetTempPath(), $"koan-exposure-{Guid.NewGuid():n}.json");
        try
        {
            File.WriteAllText(path, KoanExposureFile.Serialize([GatedRemove]));

            KoanExposureFile.Compare(path, [GatedRemove])!.Code.Should().Be(Constants.Diagnostics.Codes.ExposureMatched);
            var drifted = KoanExposureFile.Compare(path, [GatedRemove, OpenRemove])!;
            drifted.Code.Should().Be(Constants.Diagnostics.Codes.ExposureDrifted);
            drifted.Summary.Should().Contain("Order remove: open");
            KoanExposureFile.Compare(path + ".absent", [OpenRemove]).Should().BeNull("a project that keeps no file is not compared");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Staging")]
    [InlineData("Test")]
    [InlineData("Production")]
    public async Task An_open_remove_is_warned_of_by_name_and_the_host_starts_in_every_environment(string environment)
    {
        _ = Posture(environment); // the announcement does not read the environment: the same warning everywhere
        var log = new RecordingLogger();
        var record = new KoanExposureRecord();
        record.Set([OpenRemove, GatedRemove]);

        await new KoanExposureStartCheck(record, log).StartAsync(CancellationToken.None);

        log.Warnings.Should().ContainSingle().Which.Should().Contain("Order").And.Contain("[Access(remove: ...)]");
    }

    [Fact]
    public void A_gated_removal_is_not_announced()
    {
        var log = new RecordingLogger();

        KoanOpenRemove.Announce([GatedRemove], log).Should().BeEmpty("a gated removal is not open");
        log.Warnings.Should().BeEmpty();
    }

    private sealed class RecordingLogger : Microsoft.Extensions.Logging.ILogger<KoanExposureStartCheck>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning) Warnings.Add(formatter(state, exception));
        }
    }

    private static KoanEnvironmentSnapshot Posture(string environment)
        => new KoanEnvironment(new ConfigurationBuilder().Build(), new StubEnvironment(environment)).Snapshot;

    private sealed class StubEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Koan.Core.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
