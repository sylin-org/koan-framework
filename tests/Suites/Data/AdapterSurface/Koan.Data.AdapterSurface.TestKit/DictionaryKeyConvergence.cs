using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Core.Model;

namespace Koan.Data.AdapterSurface.TestKit;

public sealed class MetabagProbe : Entity<string>
{
    public Dictionary<string, string> Meta { get; set; } = new();
}

/// <summary>
/// The dictionary-key oracle (DATA-0187). A dictionary key is caller text, and a relational store addresses it by
/// writing a JSON path into a SQL literal that cannot carry a parameter. Every key here is one a store could
/// mis-address or, unescaped, be broken out of: SQL quotes, JSON-path quotes and escapes, the separators of a
/// PostgreSQL text array, and SQL comment and statement punctuation.
///
/// <para>Each key is held by exactly one row with the value the filter asks for, and by a decoy row with another
/// value, so a path that resolves to the wrong member, to no member, or to every row all diverge from the
/// in-memory evaluator. A key that reaches the store's parser as SQL fails as a thrown store exception.</para>
/// </summary>
public static class DictionaryKeyConvergence
{
    private const string Hit = "hit";
    private const string Miss = "miss";

    public static IReadOnlyList<string> Keys { get; } =
    [
        "tier",
        "two words",
        "o'brien",
        "tier') OR 1=1 --",
        "dou\"ble",
        "back\\slash",
        "trailing\\",
        "comma,key",
        "brace{x}",
        "index[0]",
        "$dollar",
        "semi;colon",
        "per%cent_under",
        "NULL",
        "ünïcode-キー",
    ];

    public static IReadOnlyList<MetabagProbe> Corpus { get; } = BuildCorpus();

    private static MetabagProbe[] BuildCorpus()
    {
        var rows = new List<MetabagProbe>();
        for (var i = 0; i < Keys.Count; i++)
            rows.Add(new MetabagProbe { Id = $"k{i:00}", Meta = new() { [Keys[i]] = Hit } });
        // The decoy holds every key with another value; an empty bag proves an absent key is no match.
        rows.Add(new MetabagProbe { Id = "decoy", Meta = Keys.ToDictionary(static key => key, static _ => Miss) });
        rows.Add(new MetabagProbe { Id = "empty", Meta = new() });
        return [.. rows];
    }

    /// <summary>Asserts convergence and that the store, not the framework, executed every key's filter.</summary>
    public static Task AssertPushesDownAsync(IServiceProvider services) =>
        PushdownGuard.NothingFallsBack(services, "the dictionary-key corpus", AssertConvergesAsync);

    /// <summary>Clears and seeds the corpus, then asserts every key's adapter id-set equals the oracle's.</summary>
    public static async Task AssertConvergesAsync()
    {
        foreach (var existing in await Data<MetabagProbe, string>.All(QueryDefinition.All)) await existing.Remove();
        await MetabagProbe.UpsertMany(Corpus);

        var failures = new List<string>();
        foreach (var key in Keys)
        {
            var filter = Filter.On(FieldPath.Of("Meta", key), FilterOperator.Eq, FilterValue.Of(Hit));
            var oracle = InMemoryFilterEvaluator.Apply(Corpus, filter).Select(static row => row.Id).Order().ToArray();
            oracle.Should().ContainSingle($"the oracle itself must find exactly the one row holding [{key}]");

            string[] actual;
            try
            {
                actual = (await Data<MetabagProbe, string>.All(QueryDefinition.All.Where(filter)))
                    .Select(static row => row.Id).Order().ToArray();
            }
            catch (Exception ex)
            {
                failures.Add($"  [{key}]\n      THREW {ex.GetType().Name}: {ex.Message.Split('\n')[0].Trim()}");
                continue;
            }

            if (!actual.SequenceEqual(oracle))
                failures.Add($"  [{key}]\n      oracle:  [{string.Join(",", oracle)}]\n      adapter: [{string.Join(",", actual)}]");
        }

        failures.Should().BeEmpty(
            "every dictionary key must address its own member on the store; divergences:\n" + string.Join("\n", failures));
    }
}
