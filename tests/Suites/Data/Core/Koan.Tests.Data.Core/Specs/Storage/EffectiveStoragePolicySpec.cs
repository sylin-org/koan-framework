using System.Runtime.CompilerServices;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Initialization;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;

namespace Koan.Tests.Data.Core.Specs.StorageOverlays;

/// <summary>
/// DATA-0183 section 7 and ADR rules 1-2: the one storage-policy resolution, every precedence row, non-inheritance, the
/// framework-entity shield, and the variant-to-root rule of the outward read.
/// </summary>
public sealed class EffectiveStoragePolicySpec
{
    private const string SourceName = "Legacy";

    [Fact]
    public void L1_a_framework_entity_ignores_the_source_layout_and_keeps_its_own()
    {
        var policy = EffectiveStoragePolicy.Resolve(typeof(FrameworkThing), Plan(layout: StorageLayout.Columns));

        policy.Layout.Should().Be(StorageLayout.Document);
        policy.LayoutReason.Should().Be(StoragePolicyCodes.LayoutShielded);
    }

    [Fact]
    public void L2_the_source_layout_wins_over_the_declaration_in_either_direction()
    {
        var columns = EffectiveStoragePolicy.Resolve(typeof(PlainThing), Plan(layout: StorageLayout.Columns));
        columns.Layout.Should().Be(StorageLayout.Columns);
        columns.LayoutReason.Should().Be(StoragePolicyCodes.LayoutSourceColumns);

        var document = EffectiveStoragePolicy.Resolve(typeof(ColumnsThing), Plan(layout: StorageLayout.Document));
        document.Layout.Should().Be(StorageLayout.Document);
        document.LayoutReason.Should().Be(StoragePolicyCodes.LayoutSourceDocument);
    }

    [Fact]
    public void L3_the_entity_declaration_selects_columns()
    {
        var policy = EffectiveStoragePolicy.Resolve(typeof(ColumnsThing), Plan());

        policy.Layout.Should().Be(StorageLayout.Columns);
        policy.LayoutReason.Should().Be(StoragePolicyCodes.LayoutEntityColumns);
    }

    [Fact]
    public void L4_and_R5_nothing_declared_is_the_default_document_and_writable()
    {
        var policy = EffectiveStoragePolicy.Resolve(typeof(PlainThing), Plan());

        policy.Layout.Should().Be(StorageLayout.Document);
        policy.LayoutReason.Should().Be(StoragePolicyCodes.LayoutDefault);
        policy.ReadOnly.Should().BeFalse();
        policy.ReadOnlyReason.Should().Be(StoragePolicyCodes.WritableDefault);
        policy.Source.Should().Be(SourceName);
        policy.IsDefault.Should().BeTrue();
    }

    [Fact]
    public void A_null_source_resolves_the_declarations_alone_on_the_default_source()
    {
        var policy = EffectiveStoragePolicy.Resolve(typeof(ReadOnlyThing), null);

        policy.Source.Should().Be(DataSourcePlan.Default.Source);
        policy.ReadOnly.Should().BeTrue();
        policy.ReadOnlyReason.Should().Be(StoragePolicyCodes.ReadOnlyEntity);
        policy.IsDefault.Should().BeFalse();
    }

    [Fact]
    public void R1_access_read_only_is_a_ceiling_the_source_setting_cannot_loosen()
    {
        var policy = EffectiveStoragePolicy.Resolve(
            typeof(PlainThing),
            Plan(access: DataSourceAccess.ReadOnly, entityReadOnly: false));

        policy.ReadOnly.Should().BeTrue();
        policy.ReadOnlyReason.Should().Be(StoragePolicyCodes.ReadOnlyAccess);
    }

    [Fact]
    public void R2_a_framework_entity_ignores_the_source_read_only_setting()
    {
        var policy = EffectiveStoragePolicy.Resolve(typeof(FrameworkThing), Plan(entityReadOnly: true));

        policy.ReadOnly.Should().BeFalse();
        policy.ReadOnlyReason.Should().Be(StoragePolicyCodes.ReadOnlyShielded);
    }

    [Fact]
    public void R3_the_source_read_only_setting_wins_over_the_declaration_in_either_direction()
    {
        var locked = EffectiveStoragePolicy.Resolve(typeof(PlainThing), Plan(entityReadOnly: true));
        locked.ReadOnly.Should().BeTrue();
        locked.ReadOnlyReason.Should().Be(StoragePolicyCodes.ReadOnlySource);

        var loosened = EffectiveStoragePolicy.Resolve(typeof(ReadOnlyThing), Plan(entityReadOnly: false));
        loosened.ReadOnly.Should().BeFalse();
        loosened.ReadOnlyReason.Should().Be(StoragePolicyCodes.WritableSource);
    }

    [Fact]
    public void R4_the_entity_declaration_makes_it_read_only()
    {
        var policy = EffectiveStoragePolicy.Resolve(typeof(ReadOnlyThing), Plan());

        policy.ReadOnly.Should().BeTrue();
        policy.ReadOnlyReason.Should().Be(StoragePolicyCodes.ReadOnlyEntity);
    }

    [Fact]
    public void A_root_deriving_from_an_abstract_base_does_not_inherit_its_layout_or_read_only()
    {
        var policy = EffectiveStoragePolicy.Resolve(typeof(DerivedRoot), Plan());

        policy.Layout.Should().Be(StorageLayout.Document, "Layout is read with inherit: false (ADR rule 1)");
        policy.ReadOnly.Should().BeFalse("ReadOnly is read with inherit: false (ADR rule 1)");
        policy.IsDefault.Should().BeTrue();
    }

    [Fact]
    public async Task A_variant_takes_its_roots_policy_on_the_roots_route()
    {
        await using var host = await StartInMemory();
        using var scope = host.Enter();

        var readOnlyVariant = EntityStoragePolicies.For(typeof(LockedVariant));
        readOnlyVariant.ReadOnly.Should().BeTrue();
        readOnlyVariant.ReadOnlyReason.Should().Be(StoragePolicyCodes.ReadOnlyEntity);
        readOnlyVariant.Should().Be(EntityStoragePolicies.For(typeof(LockedRoot)));

        var writableVariant = EntityStoragePolicies.For(typeof(OpenVariant));
        writableVariant.ReadOnly.Should().BeFalse();
        writableVariant.ReadOnlyReason.Should().Be(StoragePolicyCodes.WritableDefault);
    }

    [Fact]
    public async Task A_variant_declaring_its_own_read_only_is_refused_by_the_outward_read()
    {
        await using var host = await StartInMemory();
        using var scope = host.Enter();

        var act = () => EntityStoragePolicies.For(typeof(DeclaringVariant));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage($"{StoragePolicyCodes.VariantDeclaration}: *{nameof(DeclaringVariant)}*{nameof(OpenRoot)}*");
    }

    [Fact]
    public void The_startup_scan_refuses_a_declaring_variant_and_admits_the_rest()
    {
        var admit = () => KoanDataCoreModule.RefuseVariantDeclarations(
            [typeof(LockedRoot), typeof(LockedVariant), typeof(OpenVariant), typeof(ColumnsThing)]);
        admit.Should().NotThrow();

        var refuse = () => KoanDataCoreModule.RefuseVariantDeclarations([typeof(OpenVariant), typeof(DeclaringVariant)]);
        refuse.Should().Throw<InvalidOperationException>()
            .WithMessage($"{StoragePolicyCodes.VariantDeclaration}: *");
    }

    [Fact]
    public void Host_start_runs_the_variant_scan_over_every_discovered_entity()
    {
        // A variant that declares its own policy is refused when the host starts. The scan cannot be driven through a
        // real host here: a discovered declaring variant would refuse every host this assembly starts. The scan itself
        // is proven above; this pins that Start runs it over the discovered Entity set.
        var module = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "src", "Koan.Data.Core", "Initialization", "KoanDataCoreModule.cs"));

        module.Should().Contain("RefuseVariantDeclarations(KoanRegistry.GetDiscoveredImplementors(typeof(IEntity)));");
    }

    private static DataSourcePlan Plan(
        DataSourceAccess access = DataSourceAccess.ReadWrite,
        StorageLayout? layout = null,
        bool? entityReadOnly = null)
        => new(SourceName, "inmemory", StorageLifecycle.Managed, access, "route", "connection")
        {
            Layout = layout,
            EntityReadOnly = entityReadOnly
        };

    private static Task<IntegrationHost> StartInMemory()
        => KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .ConfigureServices(services => services.AddKoan())
            .StartAsync(TestContext.Current.CancellationToken);

    // Test output lands under %TEMP% on Windows (tests/Directory.Build.props), so the walk starts from this source file,
    // whose path [CallerFilePath] bakes in at compile time. tests/ carries its own Directory.Build.props, so the root is
    // the one that also holds src/Koan.Data.Core.
    private static string RepositoryRoot([CallerFilePath] string sourceFile = "")
    {
        var start = Path.GetDirectoryName(sourceFile);
        if (!string.IsNullOrEmpty(start))
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")) &&
                    Directory.Exists(Path.Combine(directory.FullName, "src", "Koan.Data.Core")))
                    return directory.FullName;
        throw new InvalidOperationException($"The repository root (Directory.Build.props) was not found above {sourceFile}.");
    }

    private sealed class PlainThing : Entity
    {
        public string Name { get; set; } = "";
    }

    [Storage(Layout = StorageLayout.Columns)]
    private sealed class ColumnsThing : Entity
    {
        public string Name { get; set; } = "";
    }

    [Storage(ReadOnly = true)]
    private sealed class ReadOnlyThing : Entity
    {
        public string Name { get; set; } = "";
    }

    [FrameworkEntity]
    private sealed class FrameworkThing : Entity
    {
        public string Name { get; set; } = "";
    }

    [Storage(Name = "LEGACY", Layout = StorageLayout.Columns, ReadOnly = true)]
    private abstract class AbstractLegacyBase : Entity
    {
        public string Name { get; set; } = "";
    }

    private sealed class DerivedRoot : AbstractLegacyBase;

    [Storage(ReadOnly = true)]
    private class LockedRoot : Entity
    {
        public string Name { get; set; } = "";
    }

    private sealed class LockedVariant : LockedRoot
    {
        public string Extra { get; set; } = "";
    }

    private class OpenRoot : Entity
    {
        public string Name { get; set; } = "";
    }

    private sealed class OpenVariant : OpenRoot
    {
        public string Extra { get; set; } = "";
    }

    // Private, so the registry never discovers it and no host in this assembly refuses to start.
    [Storage(ReadOnly = true)]
    private sealed class DeclaringVariant : OpenRoot
    {
        public string Extra { get; set; } = "";
    }
}
