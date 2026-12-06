using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Xunit;
using static Koan.Data.Relational.Tests.Columns.ColumnsSpecSupport;

namespace Koan.Data.Relational.Tests.Columns;

/// <summary>
/// Trap 9 (DATA-0183, 03b D15): the generated-identity setter of <see cref="Relational.Mapping.RelationalBoundModel{TEntity, TKey}"/> is
/// built without expression compilation, so a NativeAOT binding assigns a store-generated key. No lint sees an
/// <c>Expression.Compile</c>, so this spec holds the source file to it, and proves the setter still assigns.
/// </summary>
public sealed class RelationalEntityPlanAotSourceSpec
{
    private const string RepositoryMarker = "Directory.Build.props";
    private static readonly string[] PlanSource = ["src", "Koan.Data.Relational", "Mapping", "RelationalBindingPlan.cs"];

    [Fact]
    public void The_plan_source_uses_no_expression_compilation()
    {
        var text = File.ReadAllText(Path.Combine([RepositoryRoot(), .. PlanSource]));

        text.Should().NotContain("System.Linq.Expressions");
        text.Should().NotContain(".Compile(");
    }

    [Fact]
    public void A_store_generated_long_key_is_assigned_from_a_driver_value()
    {
        var plan = BoundModel<GeneratedRow, long>(GeneratedMapping());
        var row = new GeneratedRow { Name = "new" };

        plan.AssignGenerated(row, 42L);
        row.Id.Should().Be(42L);

        plan.AssignGenerated(row, 7);
        row.Id.Should().Be(7L, "the binding decodes a driver int to the key's own type");
    }

    private static MappingPlan GeneratedMapping()
    {
        var keyPath = MappingPath.Of(nameof(GeneratedRow.Id));
        var key = new MappingBindingDescriptor(
            "Key:Id->id", keyPath, MappingRole.Key, typeof(long), new PhysicalPath("id"), MappingValueShape.Scalar,
            MappingDirection.ReadWrite, MappingGeneration.Provider);
        var name = new MappingBindingDescriptor(
            "Column:Name->name", MappingPath.Of(nameof(GeneratedRow.Name)), MappingRole.Property, typeof(string),
            new PhysicalPath("name"), MappingValueShape.Scalar);
        return MappingPlanCompiler.Compile(new MappingDescriptor(
            "Default",
            typeof(GeneratedRow),
            StorageAddress.From("generated_rows"),
            new MappingIdentityDescriptor(keyPath, typeof(long), [key]),
            [key, name]));
    }

    // Test output lands under %TEMP% on Windows (tests/Directory.Build.props), and tests/ carries a Directory.Build.props
    // of its own, so the walk starts from this source file as well as the output and stops at the root holding the source.
    private static string RepositoryRoot([CallerFilePath] string sourceFile = "")
    {
        foreach (var start in new[] { Path.GetDirectoryName(sourceFile), AppContext.BaseDirectory })
        {
            if (string.IsNullOrEmpty(start)) continue;
            for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, RepositoryMarker)) &&
                    File.Exists(Path.Combine([directory.FullName, .. PlanSource])))
                    return directory.FullName;
        }
        throw new InvalidOperationException($"No {RepositoryMarker} with the relational sources above {sourceFile}.");
    }

    public sealed class GeneratedRow : Entity<long>
    {
        public string Name { get; set; } = "";
    }
}
