using Koan.Data.Core;
using Koan.Testing;
using Xunit;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>
/// Hostile strings are plain data to every store: quotes, LIKE wildcards, operator-shaped text, control characters and
/// astral code points read back exactly and match only their own holder. Value preservation and exact matching are
/// mandates with no opt-out. An id is kept exactly or refused with <see cref="ArgumentException"/> before any write,
/// never altered. The corpus is <see cref="HostileInputs"/>, shared with the entity conformance specs.
/// </summary>
public static class HostileInputConvergence
{
    /// <summary>Saves each value and asserts it reads back byte for byte.</summary>
    public static async Task AssertValuesRoundTrip()
    {
        await Clear();
        foreach (var value in HostileInputs.Values)
        {
            var saved = await new HostileValueEntity { Text = value }.Save();
            var fetched = await HostileValueEntity.Get(saved.Id);
            Assert.NotNull(fetched);
            Assert.True(string.Equals(value, fetched.Text, StringComparison.Ordinal),
                $"the value {HostileInputs.Show(value)} must read back exactly, but read back {HostileInputs.Show(fetched.Text)}.");
        }
    }

    /// <summary>An equality query for one value returns exactly its holder: wildcards and operators match literally.</summary>
    public static async Task AssertQueryMatchesExactlyItsHolder()
    {
        await Clear();
        var holders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var value in HostileInputs.Values) holders[value] = (await new HostileValueEntity { Text = value }.Save()).Id;

        foreach (var value in HostileInputs.Values)
        {
            var wanted = value;
            var found = await HostileValueEntity.Query(e => e.Text == wanted);
            Assert.True(found.Select(e => e.Id).SequenceEqual([holders[value]]),
                $"a query for {HostileInputs.Show(value)} must return exactly its holder, but returned " +
                $"[{string.Join(", ", found.Select(e => HostileInputs.Show(e.Text)))}].");
        }
    }

    /// <summary>Removing one holder leaves every other value exactly as it was.</summary>
    public static async Task AssertRemoveLeavesTheOthers()
    {
        await Clear();
        var holders = new Dictionary<string, HostileValueEntity>(StringComparer.Ordinal);
        foreach (var value in HostileInputs.Values) holders[value] = await new HostileValueEntity { Text = value }.Save();

        foreach (var value in HostileInputs.Values)
        {
            var removed = holders[value];
            await removed.Remove();
            holders.Remove(value);

            Assert.True(await HostileValueEntity.Get(removed.Id) is null,
                $"the removed value {HostileInputs.Show(value)} must be gone.");
            foreach (var (other, entity) in holders)
            {
                var fetched = await HostileValueEntity.Get(entity.Id);
                Assert.True(fetched is not null && string.Equals(other, fetched.Text, StringComparison.Ordinal),
                    $"removing {HostileInputs.Show(value)} must leave {HostileInputs.Show(other)} exactly as it was.");
            }
        }
    }

    /// <summary>An id is kept exactly or refused with <see cref="ArgumentException"/>; a refusal leaves no row behind.</summary>
    public static async Task AssertIdsKeptExactlyOrRefused()
    {
        await Clear();
        foreach (var id in HostileInputs.Ids)
        {
            try
            {
                var saved = await new HostileValueEntity { Id = id, Text = id }.Save();
                Assert.True(string.Equals(id, saved.Id, StringComparison.Ordinal),
                    $"Save must keep the id {HostileInputs.Show(id)} or refuse it, but returned {HostileInputs.Show(saved.Id)}.");
            }
            catch (ArgumentException)
            {
                continue;
            }

            var fetched = await HostileValueEntity.Get(id);
            Assert.NotNull(fetched);
            Assert.True(string.Equals(id, fetched.Id, StringComparison.Ordinal),
                $"the stored id {HostileInputs.Show(id)} must read back by that id, exactly.");
            var found = await HostileValueEntity.Query(e => e.Id == id);
            Assert.True(found.Select(e => e.Id).SequenceEqual([id]),
                $"a query for the id {HostileInputs.Show(id)} must return exactly that entity.");

            await fetched.Remove();
            Assert.True(await HostileValueEntity.Get(id) is null, $"the removed id {HostileInputs.Show(id)} must be gone.");
        }

        var left = await HostileValueEntity.All();
        Assert.True(left.Count == 0,
            $"a refused or removed id must leave no row behind, but [{string.Join(", ", left.Select(e => HostileInputs.Show(e.Id)))}] remain.");
    }

    private static async Task Clear()
    {
        foreach (var existing in await HostileValueEntity.All()) await existing.Remove();
    }
}
