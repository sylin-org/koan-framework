using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.StorageOverlays;

/// <summary>
/// DATA-0183 section 7 (ruling Q2, audit finding 3): the outward storage policy is pure. Resolving it reads the route
/// decision and constructs no repository, so describing an Entity never activates its route or adds its source to
/// readiness; only a real operation does.
/// </summary>
public sealed class StoragePolicyActivationSpec
{
    private const string OtherSource = "Other";

    [Fact]
    public async Task Resolving_the_policy_of_an_unused_entity_activates_nothing()
    {
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .WithSetting($"Koan:Data:Sources:{OtherSource}:Adapter", "inmemory")
            .WithSetting($"Koan:Data:Sources:{OtherSource}:ReadOnly", "true")
            .ConfigureServices(services => services.AddKoan())
            .StartAsync(TestContext.Current.CancellationToken);
        using var scope = host.Enter();
        var diagnostics = host.Services.GetRequiredService<IDataDiagnostics>();
        var entity = typeof(Unused).FullName!;
        // Only the Other source is inspected: nothing but Unused routes there, so background work elsewhere cannot move it.
        var participations = OtherParticipations(diagnostics);
        var sourcePlans = OtherPlans(diagnostics);

        var outward = EntityStoragePolicies.For(typeof(Unused));
        var statics = Data<Unused, string>.StoragePolicy;

        outward.Source.Should().Be(OtherSource);
        outward.ReadOnly.Should().BeTrue();
        outward.ReadOnlyReason.Should().Be(StoragePolicyCodes.ReadOnlySource);
        statics.Should().Be(outward);
        diagnostics.GetEntityConfigsSnapshot().Should().NotContain(config => config.EntityType == entity);
        OtherParticipations(diagnostics).Should().BeEquivalentTo(participations, "resolving the policy observes no participation");
        OtherPlans(diagnostics).Should().BeEquivalentTo(sourcePlans, "resolving the policy adds the source to no readiness set");

        (await Data<Unused, string>.Get("absent", TestContext.Current.CancellationToken)).Should().BeNull();

        diagnostics.GetEntityConfigsSnapshot().Should().Contain(config => config.EntityType == entity,
            "a real operation constructs the repository, which is the activation boundary");
        OtherParticipations(diagnostics).Should().NotBeEmpty("the real operation made the Other route a participant");
    }

    private static DataAdapterParticipationInfo[] OtherParticipations(IDataDiagnostics diagnostics)
        => diagnostics.GetAdapterParticipationsSnapshot().Where(participation => participation.Source == OtherSource).ToArray();

    private static DataSourcePlanInfo[] OtherPlans(IDataDiagnostics diagnostics)
        => diagnostics.GetSourcePlansSnapshot().Where(plan => plan.Source == OtherSource).ToArray();

    [DataSource(OtherSource)]
    private sealed class Unused : Entity
    {
        public string Name { get; set; } = "";
    }
}
