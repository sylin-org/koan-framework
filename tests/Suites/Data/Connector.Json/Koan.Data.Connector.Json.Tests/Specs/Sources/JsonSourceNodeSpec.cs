using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Koan.Core.Observability.Health;
using Koan.Core.Routes;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.Json.Runtime;
using Koan.Data.Core;
using Koan.Data.Core.Readiness;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Connector.Json.Tests.Specs.Sources;

/// <summary>
/// Proves JSON's D9 source node contract: read-only <see cref="IAdapterProbe"/>, unelected sources staying silent on disk,
/// gated root-directory Validate/Provision/Verify tiers, and already-provisioned Production roots serving without consent.
/// </summary>
public sealed class JsonSourceNodeSpec
{
    public sealed class JsonNodeItem : Entity
    {
        public string Name { get; set; } = "";
    }

    [Fact]
    public async Task ReadOnly_probe_never_creates_missing_directory_or_writes_temp_files()
    {
        var root = TempPath();
        var missing = Path.Combine(root, "nested", "data");
        Directory.CreateDirectory(root);
        try
        {
            var probe = JsonSourceProbe.Instance;
            var result = await probe.Probe(missing, TestContext.Current.CancellationToken);

            result.Reachable.Should().BeTrue("an accessible ancestor directory suffices before Provision runs");
            Directory.Exists(missing).Should().BeFalse();
            Directory.EnumerateFileSystemEntries(root).Should().BeEmpty();
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task Unelected_json_source_is_not_declared_required_and_does_not_touch_disk_at_boot()
    {
        var root = TempPath();
        var archive = Path.Combine(root, "archive");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>
                {
                    ["Koan:Providers:Data"] = "json",
                    ["Koan:Data:Sources:Default:json:DirectoryPath"] = Path.Combine(root, "default"),
                    ["Koan:Data:Sources:Archive:Adapter"] = "json",
                    ["Koan:Data:Sources:Archive:json:DirectoryPath"] = archive
                })
                .ConfigureServices(static s => s.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            var graph = host.Services.GetRequiredService<AdapterGraph>();
            graph.Nodes.Should().NotContain(n => n.Declaration.ElectionKey == "Archive");
            Directory.Exists(archive).Should().BeFalse();
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task Elected_json_source_in_test_provisions_root_and_reports_ready()
    {
        var root = TempPath();
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>
                {
                    ["Koan:Providers:Data"] = "json",
                    ["Koan:Data:Sources:Default:json:DirectoryPath"] = root
                })
                .ConfigureServices(static s => s.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            var graph = host.Services.GetRequiredService<AdapterGraph>();
            var registry = host.Services.GetRequiredService<DataSourceRegistry>();
            var plan = registry.GetPlan("Default", "json");
            var node = host.Services.GetRequiredService<DataSourceNodes>().Source(plan);

            await node.Ready(TestContext.Current.CancellationToken);

            node.Required.Should().BeTrue();
            node.Status.State.Should().Be(NodeState.Ready);
            Directory.Exists(root).Should().BeTrue();
            Directory.EnumerateFiles(root, "*.tmp").Should().BeEmpty();

            var health = graph.Samples().Single(s => s.Component == AdapterGraph.HealthComponentPrefix + node.Id);
            health.Status.Should().Be(HealthStatus.Healthy);
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task Elected_json_source_in_production_without_consent_refuses_to_create_missing_directory()
    {
        var root = TempPath();
        var missing = Path.Combine(root, "missing-prod");
        Directory.CreateDirectory(root);
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithEnvironment(Environments.Production)
                .WithSettings(new Dictionary<string, string?>
                {
                    ["Koan:Providers:Data"] = "json",
                    ["Koan:Data:Sources:Default:json:DirectoryPath"] = missing
                })
                .ConfigureServices(static s => s.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            var registry = host.Services.GetRequiredService<DataSourceRegistry>();
            var plan = registry.GetPlan("Default", "json");
            var node = host.Services.GetRequiredService<DataSourceNodes>().Source(plan);

            var refusal = await FluentActions.Awaiting(() => node.Ready(TestContext.Current.CancellationToken).AsTask())
                .Should().ThrowAsync<NodeNotReadyException>();

            refusal.Which.Reason.Should().Be(AdapterReason.Misconfigured);
            refusal.Which.Correction.Should().Be(ProvisioningGate.Refusal);
            node.Status.State.Should().Be(NodeState.Unavailable);
            Directory.Exists(missing).Should().BeFalse();
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task Elected_json_source_in_production_with_existing_directory_serves_without_consent()
    {
        var root = TempPath();
        Directory.CreateDirectory(root);
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithEnvironment(Environments.Production)
                .WithSettings(new Dictionary<string, string?>
                {
                    ["Koan:Providers:Data"] = "json",
                    ["Koan:Data:Sources:Default:json:DirectoryPath"] = root
                })
                .ConfigureServices(static s => s.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            using var hostScope = AppHost.PushScope(host.Services);
            await new JsonNodeItem { Name = "prod-ready" }.Save(TestContext.Current.CancellationToken);
            (await JsonNodeItem.All(TestContext.Current.CancellationToken)).Should().ContainSingle(x => x.Name == "prod-ready");
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Theory]
    [InlineData("StorageLifecycle", nameof(StorageLifecycle.External))]
    [InlineData("Access", nameof(DataSourceAccess.ReadOnly))]
    public async Task Constrained_json_source_rejects_missing_directory_then_recovers_when_created_out_of_band(
        string policyKey,
        string policyValue)
    {
        var root = TempPath();
        var dir = Path.Combine(root, "constrained");
        Directory.CreateDirectory(root);
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>
                {
                    ["Koan:Providers:Data"] = "json",
                    ["Koan:Data:Sources:Default:json:DirectoryPath"] = Path.Combine(root, "default"),
                    ["Koan:Data:Sources:Archive:Adapter"] = "json",
                    ["Koan:Data:Sources:Archive:json:DirectoryPath"] = dir,
                    [$"Koan:Data:Sources:Archive:{policyKey}"] = policyValue
                })
                .ConfigureServices(static s => s.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            using var hostScope = AppHost.PushScope(host.Services);

            using (EntityContext.Source("Archive"))
            {
                await FluentActions.Invoking(() => JsonNodeItem.All(TestContext.Current.CancellationToken))
                    .Should().ThrowAsync<DirectoryNotFoundException>();
                Directory.Exists(dir).Should().BeFalse();

                Directory.CreateDirectory(dir);
                if (policyValue == nameof(DataSourceAccess.ReadOnly))
                {
                    (await JsonNodeItem.All(TestContext.Current.CancellationToken)).Should().BeEmpty();
                    Directory.EnumerateFileSystemEntries(dir).Should().BeEmpty();
                }
                else
                {
                    // External still requires the entity file itself when no file exists, proving source validation passed.
                    await FluentActions.Invoking(() => JsonNodeItem.All(TestContext.Current.CancellationToken))
                        .Should().ThrowAsync<FileNotFoundException>();
                }
            }
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    [Fact]
    public async Task File_occupied_directory_path_reports_unavailable_misconfigured()
    {
        var root = TempPath();
        Directory.CreateDirectory(root);
        var filePath = Path.Combine(root, "not-a-directory");
        await File.WriteAllTextAsync(filePath, "occupied", TestContext.Current.CancellationToken);
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSettings(new Dictionary<string, string?>
                {
                    ["Koan:Providers:Data"] = "json",
                    ["Koan:Data:Sources:Default:json:DirectoryPath"] = filePath
                })
                .ConfigureServices(static s => s.AddKoan())
                .Start(TestContext.Current.CancellationToken);

            var registry = host.Services.GetRequiredService<DataSourceRegistry>();
            var plan = registry.GetPlan("Default", "json");
            var node = host.Services.GetRequiredService<DataSourceNodes>().Source(plan);

            await FluentActions.Awaiting(() => node.Ready(TestContext.Current.CancellationToken).AsTask())
                .Should().ThrowAsync<NodeNotReadyException>();

            node.Status.State.Should().Be(NodeState.Unavailable);
            node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
        }
        finally
        {
            DeleteDirectory(root);
        }
    }

    private static string TempPath() =>
        Path.Combine(Path.GetTempPath(), $"koan-json-node-{Guid.CreateVersion7():N}");

    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }
}
