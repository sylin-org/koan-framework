using Koan.Data.Abstractions.Filtering;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// READ-WINDOW filter classes (register R84): the expiry scope is movable and the counterpart is pinned, and a read
/// carries both. A counterpart read that keeps the isolation scope and drops the expiry scope returns a row that has
/// expired. The store here pushes everything, the counterpart included.
/// <para>Green since card RW4.</para>
/// </summary>
public sealed class FilterClassesSpec(FullWindowHost fixture) : IClassFixture<FullWindowHost>
{
    private const int Bound = 30_000;
    private readonly WindowRows<ExpiringNote> _store = fixture.Rows<ExpiringNote>();

    [Fact(Timeout = Bound)]
    public async Task A_counterpart_read_does_not_return_an_expired_row()
    {
        var now = DateTimeOffset.UtcNow;
        _store.Reset([
            new ExpiringNote { Id = "live", Title = "visible", ExpiresAt = now.AddHours(1) },
            new ExpiringNote { Id = "expired", Title = "visible", ExpiresAt = now.AddHours(-1) }
        ]);
        var visible = Filter.SameIdIn<ExpiringNote>(note => note.Title == "visible", "");

        var read = await ExpiringNote.All(QueryDefinition.All.Where(visible), TestContext.Current.CancellationToken);

        read.Select(note => note.Id).Should().Equal(["live"], "an expired row is invisible to every read, a counterpart read included");
    }
}
