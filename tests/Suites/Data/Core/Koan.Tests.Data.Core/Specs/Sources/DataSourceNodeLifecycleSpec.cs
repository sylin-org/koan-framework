using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Koan.Core.Providers;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Routing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Tests.Data.Core.Specs.Sources;

/// <summary>
/// Proves D9 through real <c>AddKoan()</c> hosts: central <c>Koan:Providers</c> election marks Data and shared
/// multi-pillar nodes required; the Data §8 pipeline runs Validate (read-only) before Provision and asks
/// <see cref="ProvisioningGate"/> before any family provision delegate executes; and bindings and variants are child
/// nodes carrying status and typed family slots (R25, R26, R33, R68).
/// </summary>
public sealed class DataSourceNodeLifecycleSpec
{
    public sealed class NodeLifecycleDoc : Entity
    {
        public string Title { get; set; } = "";
    }

    [Fact]
    public async Task Elected_and_unelected_InMemory_sources_report_expected_requiredness_through_AddKoan()
    {
        await using var host = await KoanIntegrationHost.Configure()
            .WithSettings(new Dictionary<string, string?>
            {
                ["Koan:Providers:Data"] = "inmemory",
                ["Koan:Providers:Data.Archive"] = "inmemory",
                ["Koan:Data:Sources:Scratch:Adapter"] = "inmemory"
            })
            .ConfigureServices(static s => s.AddKoan())
            .Start(TestContext.Current.CancellationToken);

        using var hostScope = AppHost.PushScope(host.Services);
        var graph = host.Services.GetRequiredService<AdapterGraph>();
        var registry = host.Services.GetRequiredService<DataSourceRegistry>();

        var defaultPlan = registry.GetPlan("Default", "inmemory");
        var archivePlan = registry.GetPlan("Archive", "inmemory");

        var defaultNode = graph.Nodes.Single(n => n.Declaration.ElectionKey == "Default" && n.Family == "data");
        var archiveNode = graph.Nodes.Single(n => n.Declaration.ElectionKey == "Archive" && n.Family == "data");

        defaultNode.Required.Should().BeTrue("Koan:Providers:Data elected Default");
        archiveNode.Required.Should().BeTrue("Koan:Providers:Data.Archive elected Archive");
        defaultNode.Declaration.Provider.Should().Be("inmemory");
        defaultNode.Declaration.Profile.Names.Should().BeEquivalentTo(defaultPlan.Source == "Default" ? archiveNode.Declaration.Profile.Names : null);

        using (EntityContext.Source("Scratch"))
            await new NodeLifecycleDoc { Title = "scratch" }.Save(TestContext.Current.CancellationToken);

        var scratchNode = graph.Nodes.Single(n => n.Declaration.ElectionKey == "Scratch" && n.Family == "data");
        scratchNode.Required.Should().BeFalse("Scratch was configured on Koan:Data:Sources only and not elected in Koan:Providers");
    }

    [Theory]
    [InlineData("Koan:Providers:Data", "shared-store", true)]
    [InlineData("Koan:Providers:Cache", "shared-store", true)]
    [InlineData("Koan:Providers:Cache", "sqlite", false)]
    public async Task Shared_two_pillar_node_is_required_when_either_pillar_elects_it(
        string key,
        string value,
        bool expectedRequired)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Koan:Providers:Data"] = "inmemory",
            [key] = value
        };
        if (string.Equals(key, "Koan:Providers:Data", StringComparison.OrdinalIgnoreCase))
            settings["Koan:Providers:Data"] = "inmemory"; // Keep real Data host runnable while declaring shared node.

        // Use explicit election key when testing Data vs Cache election of the shared backend.
        settings[key] = value;

        await using var host = await KoanIntegrationHost.Configure()
            .WithSettings(settings)
            .ConfigureServices(services =>
            {
                if (string.Equals(key, "Koan:Providers:Data", StringComparison.OrdinalIgnoreCase))
                {
                    services.AddSingleton<IDataStoreFactory, SharedStubDataFactory>();
                }

                services.AddSingleton(new NodeDeclaration("shared-store", "shared-store")
                {
                    Provider = "shared-store"
                });
                services.AddKoan();
            })
            .Start(TestContext.Current.CancellationToken);

        var graph = host.Services.GetRequiredService<AdapterGraph>();
        graph.Node("shared-store").Required.Should().Be(expectedRequired);
    }

    [Fact]
    public async Task Production_without_consent_blocks_Provision_step_before_running_and_reports_refusal()
    {
        var tracker = new LifecycleTracker(initiallyPresent: false);
        await using var host = await BootGatedHost(tracker, Environments.Production);
        using var hostScope = AppHost.PushScope(host.Services);

        var error = await FluentActions.Invoking(async () =>
        {
            using (EntityContext.Source("Gated"))
                _ = await NodeLifecycleDoc.All(TestContext.Current.CancellationToken);
        }).Should().ThrowAsync<NodeNotReadyException>();

        error.Which.Message.Should().Contain(ProvisioningGate.Refusal);
        tracker.ValidateCalls.Should().BeGreaterThanOrEqualTo(1);
        tracker.ProvisionCalls.Should().Be(0, "ProvisioningGate must refuse before any family provision delegate executes");
        tracker.VerifyCalls.Should().Be(0);

        using (EntityContext.Source("Gated"))
        {
            var gatedBinding = host.Services.GetRequiredService<SourceBindings>().For(typeof(NodeLifecycleDoc));
            gatedBinding.BindingNode.Status.State.Should().Be(NodeState.Unavailable);
            gatedBinding.BindingNode.Status.Reason.Should().Be(AdapterReason.Misconfigured);
            gatedBinding.BindingNode.Status.Correction.Should().Be(ProvisioningGate.Refusal);
            gatedBinding.Node.Status.State.Should().Be(NodeState.Degraded);
        }
    }

    [Fact]
    public async Task Already_present_Production_target_serves_without_consent_and_skips_Provision()
    {
        var tracker = new LifecycleTracker(initiallyPresent: true);
        await using var host = await BootGatedHost(tracker, Environments.Production);
        using var hostScope = AppHost.PushScope(host.Services);

        using (EntityContext.Source("Gated"))
        {
            var saved = await new NodeLifecycleDoc { Title = "present" }.Save(TestContext.Current.CancellationToken);
            saved.Title.Should().Be("present");

            var loaded = await NodeLifecycleDoc.Get(saved.Id, TestContext.Current.CancellationToken);
            loaded.Should().NotBeNull();
            loaded!.Title.Should().Be("present");
        }

        tracker.ValidateCalls.Should().Be(1);
        tracker.ProvisionCalls.Should().Be(0);
        tracker.VerifyCalls.Should().Be(1);
    }

    [Fact]
    public async Task Production_with_AllowMagicInProduction_provisions_missing_target_once_then_verifies()
    {
        var tracker = new LifecycleTracker(initiallyPresent: false);
        await using var host = await BootGatedHost(
            tracker,
            Environments.Production,
            new Dictionary<string, string?> { ["Koan:AllowMagicInProduction"] = "true" });
        using var hostScope = AppHost.PushScope(host.Services);

        using (EntityContext.Source("Gated"))
        {
            await new NodeLifecycleDoc { Title = "first" }.Save(TestContext.Current.CancellationToken);
            await new NodeLifecycleDoc { Title = "second" }.Save(TestContext.Current.CancellationToken);
        }

        tracker.ValidateCalls.Should().Be(1);
        tracker.BindingProvisionCalls.Should().Be(1);
        tracker.VariantProvisionCalls.Should().Be(1);
        tracker.VerifyCalls.Should().Be(1);
        tracker.Present.Should().BeTrue();
    }

    [Fact]
    public async Task Binding_and_variant_nodes_are_children_with_status_and_family_slots()
    {
        var tracker = new LifecycleTracker(initiallyPresent: false);
        await using var host = await BootGatedHost(tracker, "Test");
        using var hostScope = AppHost.PushScope(host.Services);

        using (EntityContext.Source("Gated"))
        {
            await new NodeLifecycleDoc { Title = "default-partition" }.Save(TestContext.Current.CancellationToken);
            using (EntityContext.Partition("eu"))
                await new NodeLifecycleDoc { Title = "eu-partition" }.Save(TestContext.Current.CancellationToken);

            var binding = host.Services.GetRequiredService<SourceBindings>().For(typeof(NodeLifecycleDoc));
            ((IDataStoreBinding)binding).SourceNode.Should().BeSameAs(binding.Node);
            ((IDataStoreBinding)binding).Plan.Source.Should().Be("Gated");

            binding.BindingNode.Parent.Should().BeSameAs(binding.Node);
            binding.BindingNode.Status.State.Should().Be(NodeState.Ready);

            var bindingSlotA = binding.Slot(node => new FamilySlotBox(node.Id));
            var bindingSlotB = binding.Slot(node => new FamilySlotBox(node.Id));
            bindingSlotA.Should().BeSameAs(bindingSlotB);

            var defaultVariant = binding.Variants.Variant(null);
            var euVariant = binding.Variants.Variant("eu");
            defaultVariant.Node.Should().NotBeNull();
            euVariant.Node.Should().NotBeNull();
            defaultVariant.Node!.Parent.Should().BeSameAs(binding.BindingNode);
            euVariant.Node!.Parent.Should().BeSameAs(binding.BindingNode);
            defaultVariant.Node.Status.State.Should().Be(NodeState.Ready);
            euVariant.Node.Status.State.Should().Be(NodeState.Ready);

            var variantSlot1 = defaultVariant.Slot(node => new FamilySlotBox(node.Id));
            var variantSlot2 = defaultVariant.Slot(node => new FamilySlotBox(node.Id));
            var euSlot = euVariant.Slot(node => new FamilySlotBox(node.Id));
            variantSlot1.Should().BeSameAs(variantSlot2);
            variantSlot1.Should().NotBeSameAs(euSlot);
        }

        tracker.ProvisionCalls.Should().Be(3, "1 binding target + 2 partition variants provisioned once each");
    }

    private static Task<IntegrationHost> BootGatedHost(
        LifecycleTracker tracker,
        string environment,
        IReadOnlyDictionary<string, string?>? extra = null)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Koan:Providers:Data"] = "inmemory",
            ["Koan:Data:Sources:Gated:Adapter"] = GatedFactory.ProviderKey,
            // This assembly declares classified fixtures; the gate under test here is provisioning.
            ["Koan:Data:AllowUnencryptedClassified"] = "true"
        };
        if (extra is not null)
        {
            foreach (var kv in extra) settings[kv.Key] = kv.Value;
        }

        return KoanIntegrationHost.Configure()
            .WithEnvironment(environment)
            .WithSettings(settings)
            .ConfigureServices(services =>
            {
                services.AddSingleton(tracker);
                services.AddSingleton<IDataStoreFactory, GatedFactory>();
                services.AddKoan();
            })
            .Start(TestContext.Current.CancellationToken);
    }

    private sealed class FamilySlotBox(string id)
    {
        public string Id { get; } = id;
    }

    private sealed class LifecycleTracker(bool initiallyPresent)
    {
        private readonly HashSet<string> _containers = initiallyPresent
            ? new HashSet<string>(["NodeLifecycleDoc"], StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        public bool Present = initiallyPresent;
        private int _validateCalls;
        private int _bindingProvisionCalls;
        private int _variantProvisionCalls;
        private int _verifyCalls;

        public int ValidateCalls => Volatile.Read(ref _validateCalls);
        public int BindingProvisionCalls => Volatile.Read(ref _bindingProvisionCalls);
        public int VariantProvisionCalls => Volatile.Read(ref _variantProvisionCalls);
        public int ProvisionCalls => BindingProvisionCalls + VariantProvisionCalls;
        public int VerifyCalls => Volatile.Read(ref _verifyCalls);

        public bool HasContainer(string name)
        {
            lock (_containers) return _containers.Contains(name);
        }

        public void RecordValidate() => Interlocked.Increment(ref _validateCalls);
        public void RecordBindingProvision() { Present = true; Interlocked.Increment(ref _bindingProvisionCalls); }

        public void RecordVariantProvision(string name)
        {
            lock (_containers) _containers.Add(name);
            Interlocked.Increment(ref _variantProvisionCalls);
        }

        public void RecordVerify() => Interlocked.Increment(ref _verifyCalls);
    }

    private sealed class GatedFactory(LifecycleTracker tracker) : IDataStoreFactory, IDataSourceNodeFactory
    {
        public const string ProviderKey = "gated-spec";
        public string Provider => ProviderKey;
        public StoreProfile Profile { get; } = new(singleWriterProcess: true, memoryResident: true);

        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
        {
            Style = StorageNamingStyle.EntityType,
            PartitionSeparator = '#'
        };

        public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
            => new()
            {
                Profile = new AdapterProfile { Names = ((INamingProvider)this).Names }
            };

        public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => new GatedStore<TEntity, TKey>(tracker);
    }

    private sealed class GatedStore<TEntity, TKey>(LifecycleTracker tracker)
        : IDataStore<TEntity, TKey>, IDataTargetLifecycle
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        private readonly Dictionary<string, Dictionary<string, StoredRecord<TEntity>>> _containers = new(StringComparer.Ordinal);
        public int? MaxItems => null;

        public DataLifecycleSteps? BindingLifecycle => new(
            Validate: (_, _) =>
            {
                tracker.RecordValidate();
                return ValueTask.FromResult(tracker.Present
                    ? DataTargetValidation.Present
                    : DataTargetValidation.Missing("Binding table is missing."));
            },
            Provision: (_, _) =>
            {
                tracker.RecordBindingProvision();
                return ValueTask.FromResult(StepVerdict.Fine);
            },
            Verify: (_, _) =>
            {
                tracker.RecordVerify();
                return ValueTask.FromResult(StepVerdict.Fine);
            });

        public DataLifecycleSteps? VariantLifecycle(ContainerName container) => new(
            Validate: (_, _) => ValueTask.FromResult(
                tracker.HasContainer(container.Value)
                    ? DataTargetValidation.Present
                    : DataTargetValidation.Missing($"Container '{container.Value}' is missing.")),
            Provision: (_, _) =>
            {
                tracker.RecordVariantProvision(container.Value);
                _containers.TryAdd(container.Value, new Dictionary<string, StoredRecord<TEntity>>(StringComparer.Ordinal));
                return ValueTask.FromResult(StepVerdict.Fine);
            });

        public Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
            => Task.FromResult(_containers.TryGetValue(container.Value, out var rows) ? rows.GetValueOrDefault(key.Text) : null);

        public Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
        {
            if (!_containers.TryGetValue(container.Value, out var rows))
                _containers[container.Value] = rows = new Dictionary<string, StoredRecord<TEntity>>(StringComparer.Ordinal);
            rows[key.Text] = record;
            return Task.CompletedTask;
        }

        public Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
            => Task.FromResult(_containers.TryGetValue(container.Value, out var rows) && rows.Remove(key.Text));

        public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
            ScanRequest request,
            ContainerName container,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            if (_containers.TryGetValue(container.Value, out var rows))
            {
                foreach (var row in rows.Values)
                {
                    ct.ThrowIfCancellationRequested();
                    yield return row;
                }
            }
        }

        public Task<long?> Clear(ContainerName container, CancellationToken ct)
        {
            if (!_containers.TryGetValue(container.Value, out var rows)) return Task.FromResult<long?>(0);
            var count = rows.Count;
            rows.Clear();
            return Task.FromResult<long?>(count);
        }
    }

    private sealed class SharedStubDataFactory : IDataStoreFactory
    {
        public string Provider => "shared-store";
        public StoreProfile Profile { get; } = new(singleWriterProcess: true, memoryResident: true);
        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new();
        public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull => throw new NotSupportedException();
    }
}
