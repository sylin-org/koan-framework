using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.SoftDelete;
using Koan.Testing.Containers;
using Xunit;

namespace Koan.Data.SoftDelete.Tests;

/// <summary>
/// R37: whether a remove kept its row is the remove's own fact (<c>EntityLifecycleContext.RowKept</c>), set from the
/// delete override that remove applied, not read from the type or the host's registry. A soft remove keeps the row, a
/// target-scoped hard delete of the same entity does not, and an entity without an override never does. Blob and
/// derivation GC read this fact in their <c>AfterRemove</c> hooks.
/// </summary>
public sealed class SoftDeleteRowKeptSpec(SqliteFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqliteFixture>(fixture, output)
{
    [SoftDelete]
    public sealed class Kept : Entity { public string Title { get; set; } = ""; }

    public sealed class Plain : Entity { public string Title { get; set; } = ""; }

    [Fact(DisplayName = "AfterRemove learns from the remove whether it kept the row: soft remove, mass remove, hard delete, no override")]
    public async Task AfterRemove_reads_whether_the_remove_kept_the_row()
    {
        RequireBackingStore();
        var kept = new List<(string Id, bool RowKept)>();
        var plain = new List<(string Id, bool RowKept)>();
        await using var host = await Boot(() =>
        {
            Kept.Lifecycle.AfterRemove(context => kept.Add((context.Current.Id, context.RowKept)));
            Plain.Lifecycle.AfterRemove(context => plain.Add((context.Current.Id, context.RowKept)));
        });
        using var _ = Lease(NewPartition());

        var soft = await new Kept { Title = "soft" }.Save();
        var many = await new Kept { Title = "many" }.Save();
        var hard = await new Kept { Title = "hard" }.Save();
        var gone = await new Plain { Title = "gone" }.Save();

        (await soft.Remove()).Should().BeTrue();
        (await Kept.Remove(new[] { many.Id })).Should().Be(1);
        (await hard.HardDelete()).Should().BeTrue();
        (await gone.Remove()).Should().BeTrue();

        kept.Should().Equal((soft.Id, true), (many.Id, true), (hard.Id, false));
        plain.Should().Equal((gone.Id, false));
        EntityDescriptor.For(typeof(Kept)).IsSoftDelete.Should().BeTrue("the descriptor keeps the type fact");
    }
}
