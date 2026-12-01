using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.StorageOverlays;

/// <summary>
/// DATA-0183 facts (04 section 10): every non-default storage decision is recorded once its repository exists, a
/// Columns layout on an adapter that does not honour it says so, framework entities record their shield, and the
/// default policy records nothing.
/// </summary>
public sealed class StorageFactsSpec
{
    private const string NextSource = "Next";
    private const string ShieldedSource = "Shielded";

    [Fact]
    public async Task Non_default_decisions_are_facts_and_the_default_is_silent()
    {
        var root = Path.Combine(Path.GetTempPath(), "Koan-StorageFacts", Guid.CreateVersion7().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
                .WithSetting("Koan:Data:Sqlite:ConnectionString", $"Data Source={Path.Combine(root, "facts.sqlite")}")
                .WithSetting($"Koan:Data:Sources:{NextSource}:Adapter", "inmemory")
                .WithSetting($"Koan:Data:Sources:{NextSource}:ReadOnly", "false")
                .WithSetting($"Koan:Data:Sources:{ShieldedSource}:Adapter", "inmemory")
                .WithSetting($"Koan:Data:Sources:{ShieldedSource}:Layout", "Columns")
                .WithSetting($"Koan:Data:Sources:{ShieldedSource}:ReadOnly", "true")
                .ConfigureServices(services => services.AddKoan())
                .StartAsync(TestContext.Current.CancellationToken);
            using var scope = host.Enter();
            var data = host.Services.GetRequiredService<IDataService>();

            _ = data.GetRepository<ColumnsOnInMemory, string>();
            _ = data.GetRepository<ColumnsOnSqlite, string>();
            _ = data.GetRepository<LoosenedReference, string>();
            _ = data.GetRepository<ShieldedLedger, string>();
            _ = data.GetRepository<PlainNote, string>();

            var facts = host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts;

            var notApplicable = Single(facts, StoragePolicyCodes.LayoutFact, typeof(ColumnsOnInMemory), "Default");
            notApplicable.State.Should().Be(KoanFactState.Defaulted);
            notApplicable.ReasonCode.Should().Be(StoragePolicyCodes.LayoutNotApplicable);
            notApplicable.Summary.Should().Contain("stores it as a document");

            var elected = Single(facts, StoragePolicyCodes.LayoutFact, typeof(ColumnsOnSqlite), "Default");
            elected.State.Should().Be(KoanFactState.Selected);
            elected.ReasonCode.Should().Be(StoragePolicyCodes.LayoutEntityColumns);
            elected.Summary.Should().Contain("binds columns");

            var loosened = Single(facts, StoragePolicyCodes.ReadOnlyFact, typeof(LoosenedReference), NextSource);
            loosened.State.Should().Be(KoanFactState.Selected);
            loosened.ReasonCode.Should().Be(StoragePolicyCodes.WritableSource);
            loosened.Summary.Should().Contain($"Koan:Data:Sources:{NextSource}:ReadOnly=false overrides [Storage(ReadOnly = true)]");

            var layoutShield = Single(facts, StoragePolicyCodes.LayoutFact, typeof(ShieldedLedger), ShieldedSource);
            layoutShield.State.Should().Be(KoanFactState.Defaulted);
            layoutShield.ReasonCode.Should().Be(StoragePolicyCodes.LayoutShielded);
            var readOnlyShield = Single(facts, StoragePolicyCodes.ReadOnlyFact, typeof(ShieldedLedger), ShieldedSource);
            readOnlyShield.State.Should().Be(KoanFactState.Defaulted);
            readOnlyShield.ReasonCode.Should().Be(StoragePolicyCodes.ReadOnlyShielded);

            facts.Should().NotContain(fact => fact.Subject == Subject(typeof(PlainNote), "Default"),
                "the default policy records nothing, so the greenfield fact set is unchanged");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { /* best effort */ }
        }
    }

    private static KoanFact Single(IEnumerable<KoanFact> facts, string code, Type entity, string source)
        => facts.Single(fact => fact.Code == code && fact.Subject == Subject(entity, source));

    private static string Subject(Type entity, string source) => $"storage:{entity.FullName}@{source}";

    [Storage(Layout = StorageLayout.Columns)]
    private sealed class ColumnsOnInMemory : Entity
    {
        public string Name { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    [Storage(Layout = StorageLayout.Columns)]
    private sealed class ColumnsOnSqlite : Entity
    {
        public string Name { get; set; } = "";
    }

    [DataSource(NextSource)]
    [Storage(ReadOnly = true)]
    private sealed class LoosenedReference : Entity
    {
        public string Name { get; set; } = "";
    }

    [DataSource(ShieldedSource)]
    [FrameworkEntity]
    private sealed class ShieldedLedger : Entity
    {
        public string Name { get; set; } = "";
    }

    private sealed class PlainNote : Entity
    {
        public string Name { get; set; } = "";
    }
}
