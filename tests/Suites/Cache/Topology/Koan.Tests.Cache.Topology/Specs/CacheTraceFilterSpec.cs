using Koan.Cache.Diagnostics;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Testing.Integration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Tests.Cache.Topology.Specs;

/// <summary>
/// The per-key trace filter is an immutable value its host reads once from its own configuration: two hosts in one
/// process follow their own keys, and a filter is constructed directly where no host is under test.
/// </summary>
public sealed class CacheTraceFilterSpec
{
    /// <summary>Records every log invocation for later assertion.</summary>
    private sealed class CapturingLogger : ILogger
    {
        public List<(LogLevel level, string message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, formatter(state, exception)));
    }

    [Fact]
    public void ShouldTrace_returns_true_only_for_exact_configured_key()
    {
        var filter = new CacheTraceFilter("Todo:_:abc-123");

        filter.ShouldTrace("Todo:_:abc-123").Should().BeTrue();
        filter.ShouldTrace("Todo:_:abc-124").Should().BeFalse();
        filter.ShouldTrace("Other:_:abc-123").Should().BeFalse();
    }

    [Fact]
    public void ShouldTrace_is_case_sensitive()
    {
        var filter = new CacheTraceFilter("Todo:_:ABC");

        filter.ShouldTrace("Todo:_:abc").Should().BeFalse();
        filter.ShouldTrace("Todo:_:ABC").Should().BeTrue();
    }

    [Fact]
    public void ShouldTrace_with_no_configuration_always_false()
    {
        CacheTraceFilter.None.ShouldTrace("anything").Should().BeFalse();
        new CacheTraceFilter("   ").IsEnabled.Should().BeFalse();
        CacheTraceFilter.From(null).IsEnabled.Should().BeFalse();
    }

    [Fact]
    public void LogIfTraced_emits_Information_only_on_match()
    {
        var filter = new CacheTraceFilter("hot-key");
        var logger = new CapturingLogger();

        filter.LogIfTraced(logger, "hot-key", "fetch", outcome: "hit");
        filter.LogIfTraced(logger, "cold-key", "fetch", outcome: "hit");

        logger.Entries.Should().ContainSingle();
        logger.Entries[0].level.Should().Be(LogLevel.Information);
        logger.Entries[0].message.Should().Contain("hot-key").And.Contain("fetch").And.Contain("hit");
    }

    [Fact]
    public void Empty_or_null_key_never_traces()
    {
        var filter = new CacheTraceFilter("anything");

        filter.ShouldTrace("").Should().BeFalse();
        filter.ShouldTrace(null!).Should().BeFalse();
    }

    [Fact]
    public void The_trace_key_is_read_from_configuration_with_its_source()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [CacheTraceFilter.ConfigurationKey] = " Todo:_:abc " })
            .Build();

        var read = CacheTraceFilter.Read(configuration);

        read.UsedDefault.Should().BeFalse();
        read.Source.Should().Be(BootSettingSource.AppSettings);
        CacheTraceFilter.From(configuration).TraceKey.Should().Be("Todo:_:abc");
    }

    [Fact]
    public async Task A_trace_key_configured_in_one_host_is_not_followed_by_a_host_beside_it()
    {
        await using var traced = await KoanIntegrationHost.Configure()
            .WithSetting(CacheTraceFilter.ConfigurationKey, "Todo:_:hot")
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);
        await using var plain = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .Start(TestContext.Current.CancellationToken);

        var tracedFilter = traced.Services.GetRequiredService<CacheInstrumentation>().Trace;
        var plainFilter = plain.Services.GetRequiredService<CacheInstrumentation>().Trace;

        tracedFilter.ShouldTrace("Todo:_:hot").Should().BeTrue();
        plainFilter.IsEnabled.Should().BeFalse("the key was configured in the other host only");
        plainFilter.ShouldTrace("Todo:_:hot").Should().BeFalse();
    }
}
