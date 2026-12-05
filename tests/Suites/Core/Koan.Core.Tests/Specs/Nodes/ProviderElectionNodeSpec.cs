using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Providers;
using Koan.Core.Routes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Tests.Core.Unit.Specs.Nodes;

/// <summary>
/// <c>Koan:Providers</c> is read once per host and marks every elected node required: pillar-scoped nodes require an
/// election matching their pillar (and optional sub-key), while shared multi-pillar nodes become required whenever any
/// pillar elects them (ARCH-0151 core §12 decision 4, R33).
/// </summary>
public sealed class ProviderElectionNodeSpec
{
    [Fact]
    public async Task Reads_Koan_Providers_once_per_host_and_marks_only_elected_pillar_nodes_required()
    {
        var backed = new MutableConfigurationSource(new Dictionary<string, string?>
        {
            ["Koan:Providers:Data"] = "memory",
            ["Koan:Providers:Data.Archive"] = "json",
            ["Koan:Providers:Cache"] = "redis"
        });
        var config = new ConfigurationBuilder().Add(backed).Build();

        using var firstHost = new HostBuilder()
            .ConfigureServices(services =>
            {
                services.AddSingleton<IConfiguration>(config);
                services.AddKoanCore();
                services.AddSingleton(new NodeDeclaration("data:inmemory:Default", "data")
                {
                    Provider = "inmemory",
                    ProviderAliases = ["memory"],
                    Pillar = "Data",
                    ElectionKey = "Default"
                });
                services.AddSingleton(new NodeDeclaration("data:json:Archive", "data")
                {
                    Provider = "json",
                    Pillar = "Data",
                    ElectionKey = "Archive"
                });
                services.AddSingleton(new NodeDeclaration("data:inmemory:Scratch", "data")
                {
                    Provider = "inmemory",
                    ProviderAliases = ["memory"],
                    Pillar = "Data",
                    ElectionKey = "Scratch"
                });
                services.AddSingleton(new NodeDeclaration("data:json:Unused", "data")
                {
                    Provider = "json",
                    Pillar = "Data",
                    ElectionKey = "Default"
                });
            })
            .Build();

        await firstHost.StartAsync(TestContext.Current.CancellationToken);
        var elections = firstHost.Services.GetRequiredService<ProviderElections>();
        var graph = firstHost.Services.GetRequiredService<AdapterGraph>();

        graph.Node("data:inmemory:Default").Required.Should().BeTrue();
        graph.Node("data:json:Archive").Required.Should().BeTrue();
        graph.Node("data:inmemory:Scratch").Required.Should().BeFalse();
        graph.Node("data:json:Unused").Required.Should().BeFalse();

        // Mutating configuration after host composition does not alter the once-read election snapshot.
        backed["Koan:Providers:Data.Scratch"] = "inmemory";
        elections.Get("Data", "Scratch").Should().BeNull();
        graph.Node("data:inmemory:Scratch").Required.Should().BeFalse();

        // A second host in the same process builds its own independent snapshot.
        using var secondGraph = new AdapterGraph(TimeProvider.System, configuration: config);
        secondGraph.Elections.Get("Data", "Scratch").Should().Be("inmemory");
        var secondScratch = secondGraph.Declare(new NodeDeclaration("data:inmemory:Scratch", "data")
        {
            Provider = "inmemory",
            ProviderAliases = ["memory"],
            Pillar = "Data",
            ElectionKey = "Scratch"
        });
        secondScratch.Required.Should().BeTrue();

        await firstHost.StopAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Koan:Providers:Data", "redis")]
    [InlineData("Koan:Providers:Cache", "redis")]
    [InlineData("Koan:Providers:Cache.Remote", "redis")]
    public void Shared_multi_pillar_node_is_required_when_any_pillar_or_subkey_elects_it(string key, string value)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [key] = value })
            .Build();
        using var graph = new AdapterGraph(TimeProvider.System, configuration: config);

        var redis = graph.Declare(new NodeDeclaration("redis", "redis")
        {
            Provider = "redis"
        });

        redis.Required.Should().BeTrue();
    }

    [Fact]
    public void Unelected_shared_node_is_not_required_and_election_propagates_to_dependencies()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Providers:Data"] = "primary",
                ["Koan:Providers:Cache"] = "sqlite"
            })
            .Build();
        using var graph = new AdapterGraph(TimeProvider.System, configuration: config);

        var dep = graph.Declare(new NodeDeclaration("backend:dep", "infra"));
        var elected = graph.Declare(new NodeDeclaration("data:primary", "data")
        {
            Provider = "primary",
            Pillar = "Data",
            ElectionKey = "Default",
            Dependencies = [NodeDependency.On("backend:dep")]
        });
        var sharedUnused = graph.Declare(new NodeDeclaration("redis", "redis")
        {
            Provider = "redis"
        });
        var misconfiguredElected = graph.Declare(new NodeDeclaration("data:primary:broken", "data")
        {
            Provider = "primary",
            Pillar = "Data",
            Owner = new ProbeOnly()
        });

        elected.Required.Should().BeTrue();
        dep.Required.Should().BeTrue();
        sharedUnused.Required.Should().BeFalse();
        misconfiguredElected.Required.Should().BeTrue();
        misconfiguredElected.Status.State.Should().Be(NodeState.Unavailable);
        misconfiguredElected.Status.Reason.Should().Be(AdapterReason.NotConfigured);
    }

    [Theory]
    [InlineData("Koan:Providers:Data:Archive", "Archive")]
    [InlineData("Koan:Providers:Data:Default", null)]
    [InlineData("Koan:Data:Provider", null)]
    [InlineData("Koan:Data:Providers:Archive", "Archive")]
    [InlineData("Koan:Data:Archive:Provider", "Archive")]
    public void Removed_legacy_provider_preference_aliases_are_ignored(string key, string? subKey)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [key] = "json" })
            .Build();

        KoanProviderPreferences.Get(config, "Data", subKey).Should().BeNull();
        KoanProviderPreferences.GetSubKeys(config, "Data").Should().BeEmpty();

        using var graph = new AdapterGraph(TimeProvider.System, configuration: config);
        graph.Elections.Get("Data", subKey).Should().BeNull();
        graph.Elections.GetSubKeys("Data").Should().BeEmpty();
        var node = graph.Declare(new NodeDeclaration("data:json:Archive", "data")
        {
            Provider = "json",
            Pillar = "Data",
            ElectionKey = subKey ?? "Default"
        });
        node.Required.Should().BeFalse();
    }

    private sealed class ProbeOnly : IAdapterProbe
    {
        public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
            => ValueTask.FromResult(ProbeResult.Reached("ok"));
    }

    private sealed class MutableConfigurationSource(Dictionary<string, string?> initial) : IConfigurationSource, IConfigurationProvider
    {
        public string? this[string key]
        {
            get => Data.GetValueOrDefault(key);
            set => Data[key] = value;
        }

        private Dictionary<string, string?> Data { get; } = new(initial, StringComparer.OrdinalIgnoreCase);

        public IConfigurationProvider Build(IConfigurationBuilder builder) => this;
        public bool TryGet(string key, out string? value) => Data.TryGetValue(key, out value);
        public void Set(string key, string? value) => Data[key] = value;
        public void Load() { }
        public Microsoft.Extensions.Primitives.IChangeToken GetReloadToken() => new NullChangeToken();

        public IEnumerable<string> GetChildKeys(IEnumerable<string> earlierKeys, string? parentPath)
        {
            var prefix = parentPath is null ? string.Empty : parentPath + ConfigurationPath.KeyDelimiter;
            var results = new List<string>();
            foreach (var key in Data.Keys)
            {
                if (parentPath is null)
                {
                    var idx = key.IndexOf(ConfigurationPath.KeyDelimiter, StringComparison.Ordinal);
                    results.Add(idx < 0 ? key : key[..idx]);
                }
                else if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    var rest = key[prefix.Length..];
                    var idx = rest.IndexOf(ConfigurationPath.KeyDelimiter, StringComparison.Ordinal);
                    results.Add(idx < 0 ? rest : rest[..idx]);
                }
            }

            results.AddRange(earlierKeys);
            results.Sort(StringComparer.OrdinalIgnoreCase);
            return results;
        }

        private sealed class NullChangeToken : Microsoft.Extensions.Primitives.IChangeToken
        {
            public bool HasChanged => false;
            public bool ActiveChangeCallbacks => false;
            public IDisposable RegisterChangeCallback(Action<object?> callback, object? state) => EmptyDisposable.Instance;

            private sealed class EmptyDisposable : IDisposable
            {
                public static readonly EmptyDisposable Instance = new();
                public void Dispose() { }
            }
        }
    }
}
