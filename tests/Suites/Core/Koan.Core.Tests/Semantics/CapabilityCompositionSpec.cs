using System.IO;
using AwesomeAssertions;
using Koan.Core.Composition;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Hosting.Registry;
using Koan.Core.Semantics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Core.Tests.Semantics;

public sealed class CapabilityCompositionSpec
{
    private const string ProviderAId = "Test.ProviderA";
    private const string ProviderBId = "Test.ProviderB";
    private const string BridgeId = "Test.Bridge";
    private const string ChainedBridgeId = "Test.ChainedBridge";
    private const string ConsumerId = "Test.Consumer";

    [Fact]
    public void ActivatesWhen_promotes_bridge_only_when_all_required_capabilities_are_active()
    {
        var partialManifest = Manifest($"reference|package|{ProviderAId}|{ProviderAId}");
        var descriptors = new[]
        {
            new SemanticComponentDescriptor(
                ProviderAId,
                typeof(ProviderAModule),
                static () => new ProviderAModule(),
                provides: ["cap.alpha"]),
            new SemanticComponentDescriptor(
                ProviderBId,
                typeof(ProviderBModule),
                static () => new ProviderBModule(),
                provides: ["cap.beta"]),
            new SemanticComponentDescriptor(
                BridgeId,
                typeof(BridgeModule),
                static () => new BridgeModule(),
                provides: ["cap.bridge"],
                activatesWhen: ["cap.alpha", "cap.beta"]),
            new SemanticComponentDescriptor(
                ChainedBridgeId,
                typeof(ChainedBridgeModule),
                static () => new ChainedBridgeModule(),
                activatesWhen: ["cap.bridge"]),
        };

        var partial = SemanticActivationCompiler.Compile(partialManifest, descriptors);
        partial.Problems.Should().BeEmpty();
        partial.ActiveIds.Should().Equal(new SemanticId(ProviderAId));
        partial.InactiveIds.Should().Contain(new SemanticId(BridgeId));
        partial.InactiveIds.Should().Contain(new SemanticId(ChainedBridgeId));

        var fullManifest = Manifest(
            $"reference|package|{ProviderAId}|{ProviderAId}",
            $"reference|package|{ProviderBId}|{ProviderBId}");
        var full = SemanticActivationCompiler.Compile(fullManifest, descriptors);

        full.Problems.Should().BeEmpty();
        full.ActiveIds.Should().BeEquivalentTo([
            new SemanticId(ProviderAId),
            new SemanticId(ProviderBId),
            new SemanticId(BridgeId),
            new SemanticId(ChainedBridgeId)
        ]);
        var bridgeDecision = full.Decisions.Single(d => d.Component == new SemanticId(BridgeId));
        bridgeDecision.State.Should().Be(SemanticDecisionState.Active);
        bridgeDecision.Reason.Should().Be("capability-bridge");
        bridgeDecision.Evidence!.Source.Should().Be("cap.alpha+cap.beta");
    }

    [Fact]
    public void Missing_required_capability_fails_with_corrective_problem()
    {
        var manifest = Manifest($"reference|package|{ConsumerId}|{ConsumerId}");
        var descriptorsWithInactiveProvider = new[]
        {
            new SemanticComponentDescriptor(
                ConsumerId,
                typeof(ConsumerModule),
                static () => new ConsumerModule(),
                requires: ["cap.alpha"]),
            new SemanticComponentDescriptor(
                ProviderAId,
                typeof(ProviderAModule),
                static () => new ProviderAModule(),
                provides: ["cap.alpha"]),
        };

        var constitutionWithProvider = SemanticActivationCompiler.Compile(manifest, descriptorsWithInactiveProvider);
        constitutionWithProvider.Problems.Should().ContainSingle(p =>
            p.Owner == new SemanticId(ConsumerId)
            && p.Reason == "missing-required-capability"
            && p.Correction.Contains(ProviderAId, StringComparison.Ordinal));

        var constitutionWithoutProvider = SemanticActivationCompiler.Compile(manifest, [descriptorsWithInactiveProvider[0]]);
        constitutionWithoutProvider.Problems.Should().ContainSingle(p =>
            p.Owner == new SemanticId(ConsumerId)
            && p.Reason == "missing-required-capability"
            && p.Correction.Contains("cap.alpha", StringComparison.Ordinal));
    }

    [Fact]
    public void Provider_module_registers_before_consumer_module_via_capability_edges()
    {
        // Note ConsumerId ("Test.Consumer") sorts before ProviderId ("Test.ZProvider") ordinally,
        // so only capability ordering forces Provider before Consumer.
        const string zProviderId = "Test.ZProvider";
        var manifest = Manifest(
            $"reference|package|{ConsumerId}|{ConsumerId}",
            $"reference|package|{zProviderId}|{zProviderId}");
        var descriptors = new[]
        {
            new SemanticComponentDescriptor(
                ConsumerId,
                typeof(ConsumerModule),
                static () => new ConsumerModule(),
                requires: ["cap.alpha"]),
            new SemanticComponentDescriptor(
                zProviderId,
                typeof(ProviderAModule),
                static () => new ProviderAModule(),
                provides: ["cap.alpha"]),
        };

        var constitution = SemanticActivationCompiler.Compile(manifest, descriptors);
        var runtime = SemanticModuleRuntime.Create(constitution);

        runtime.OrderLifecycleTypes().Should().Equal(typeof(ProviderAModule), typeof(ConsumerModule));
    }

    [Fact]
    public void Manifest_loader_reads_capability_attributes_from_module_types()
    {
        var provides = typeof(AttributedBridgeModule)
            .GetCustomAttributes(typeof(ProvidesCapabilityAttribute), inherit: false)
            .Cast<ProvidesCapabilityAttribute>()
            .Select(static a => a.Capability)
            .ToArray();
        var requires = typeof(AttributedBridgeModule)
            .GetCustomAttributes(typeof(RequiresCapabilityAttribute), inherit: false)
            .Cast<RequiresCapabilityAttribute>()
            .Select(static a => a.Capability)
            .ToArray();
        var activatesWhen = typeof(AttributedBridgeModule)
            .GetCustomAttributes(typeof(ActivatesWhenAttribute), inherit: false)
            .Cast<ActivatesWhenAttribute>()
            .SelectMany(static a => a.Capabilities)
            .ToArray();

        provides.Should().Equal("cap.out");
        requires.Should().Equal("cap.req");
        activatesWhen.Should().BeEquivalentTo(["cap.a", "cap.b"]);
    }

    private static KoanApplicationReferenceManifest Manifest(params string[] records)
    {
        using var reader = new StringReader(string.Join(
            Environment.NewLine,
            new[] { "schema|1" }.Concat(records)));
        return KoanApplicationReferenceManifest.Parse(reader);
    }

    private sealed class ProviderAModule : KoanModule;
    private sealed class ProviderBModule : KoanModule;
    private sealed class BridgeModule : KoanModule;
    private sealed class ChainedBridgeModule : KoanModule;
    private sealed class ConsumerModule : KoanModule;

    [ProvidesCapability("cap.out")]
    [RequiresCapability("cap.req")]
    [ActivatesWhen("cap.a", "cap.b")]
    private sealed class AttributedBridgeModule : KoanModule;
}
