using Koan.Data.Abstractions.Annotations;
using Microsoft.Extensions.Configuration;

namespace Koan.Tests.Data.Core.Specs.StorageOverlays;

/// <summary>
/// DATA-0183 source keys (02 section 1, 03a section 1.4, failures F0a/F0b): <c>Koan:Data:Sources:{s}:Layout</c> and
/// <c>:ReadOnly</c> reach the immutable source plan, are framework keys rather than adapter settings, and an unsupported
/// value fails boot naming the key and the valid choices.
/// </summary>
public sealed class DataSourceStorageKeysSpec
{
    [Fact]
    public void Layout_and_read_only_reach_the_plan_case_insensitively_and_never_the_adapter_settings()
    {
        var registry = Discover(new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:X:Adapter"] = "inmemory",
            ["Koan:Data:Sources:X:Layout"] = "columns",
            ["Koan:Data:Sources:X:ReadOnly"] = "TRUE",
            ["Koan:Data:Sources:X:CommandTimeout"] = "12"
        });

        var source = registry.GetSource("X")!;
        source.Layout.Should().Be(StorageLayout.Columns);
        source.ReadOnly.Should().BeTrue();
        source.Settings.Should().NotContainKey("Layout").And.NotContainKey("ReadOnly");
        source.Settings.Should().ContainKey("CommandTimeout");

        var plan = registry.GetPlan("X", "inmemory");
        plan.Layout.Should().Be(StorageLayout.Columns);
        plan.EntityReadOnly.Should().BeTrue();
        plan.Settings.Should().NotContainKey("Layout").And.NotContainKey("ReadOnly");
    }

    [Fact]
    public void Absent_keys_leave_the_plan_honouring_each_entitys_declaration()
    {
        var registry = Discover(new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:Y:Adapter"] = "inmemory",
            ["Koan:Data:Sources:Y:Layout"] = "Document",
            ["Koan:Data:Sources:Y:ReadOnly"] = "false",
            ["Koan:Data:Sources:Z:Adapter"] = "inmemory"
        });

        var explicitDocument = registry.GetPlan("Y", "inmemory");
        explicitDocument.Layout.Should().Be(StorageLayout.Document);
        explicitDocument.EntityReadOnly.Should().BeFalse();

        var unset = registry.GetPlan("Z", "inmemory");
        unset.Layout.Should().BeNull();
        unset.EntityReadOnly.Should().BeNull();
    }

    [Fact]
    public void An_unsupported_layout_fails_boot_with_the_valid_choices()
    {
        var act = () => Discover(new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:X:Adapter"] = "inmemory",
            ["Koan:Data:Sources:X:Layout"] = "Flat"
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Configuration 'Koan:Data:Sources:X:Layout' has unsupported value 'Flat'. Use one of: Document, Columns.");
    }

    [Fact]
    public void An_unsupported_read_only_value_fails_boot_with_the_valid_choices()
    {
        var act = () => Discover(new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:X:Adapter"] = "inmemory",
            ["Koan:Data:Sources:X:ReadOnly"] = "maybe"
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Configuration 'Koan:Data:Sources:X:ReadOnly' has unsupported value 'maybe'. Use one of: true, false.");
    }

    private static DataSourceRegistry Discover(Dictionary<string, string?> values)
    {
        var registry = new DataSourceRegistry();
        registry.DiscoverFromConfiguration(new ConfigurationBuilder().AddInMemoryCollection(values).Build());
        return registry;
    }
}
