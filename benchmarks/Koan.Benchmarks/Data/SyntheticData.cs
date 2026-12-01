using System.Text;
using Koan.Benchmarks.Harness;

namespace Koan.Benchmarks.Data;

/// <summary>
/// Deterministic datasets. Every generator takes the fixed <see cref="BenchmarkConstants.Seed"/> (offset per dataset),
/// so two runs, and both sides of a pair, see identical rows. Word choice is skewed toward the front of the vocabulary
/// so term frequencies vary the way natural text does and BM25's inverse document frequency has something to weigh.
/// </summary>
internal static class SyntheticData
{
    private static readonly string[] Vocabulary =
    [
        "garden", "soil", "water", "harvest", "seed", "compost", "sun", "shade", "plot", "bed",
        "tomato", "pepper", "lettuce", "herb", "basil", "mint", "carrot", "onion", "garlic", "bean",
        "irrigation", "drip", "hose", "valve", "timer", "sensor", "humidity", "temperature", "reading", "alert",
        "member", "volunteer", "schedule", "rotation", "season", "spring", "summer", "autumn", "winter", "frost",
        "mulch", "straw", "worm", "beetle", "aphid", "ladybug", "pollinator", "bee", "flower", "blossom",
        "trellis", "stake", "fence", "gate", "path", "gravel", "brick", "barrow", "shovel", "rake",
        "solar", "battery", "pump", "tank", "rain", "barrel", "gutter", "runoff", "drainage", "puddle",
        "orchard", "apple", "pear", "plum", "cherry", "graft", "prune", "branch", "root", "leaf",
        "greenhouse", "seedling", "transplant", "germinate", "sprout", "nursery", "tray", "lamp", "heat", "vent",
        "market", "stall", "basket", "share", "swap", "recipe", "pickle", "preserve", "jam", "cider",
        "workshop", "lesson", "guide", "checklist", "logbook", "ledger", "budget", "grant", "donation", "harvestfest",
        "nitrogen", "phosphorus", "potassium", "acidity", "lime", "manure", "biochar", "cover", "clover", "rye",
    ];

    /// <summary>Two-word queries over mid-frequency vocabulary, so each matches a real share of the corpus.</summary>
    public static readonly string[] SearchQueries =
    [
        "drip irrigation",
        "solar pump",
        "compost worm",
        "tomato trellis",
        "rain barrel",
        "frost cover",
        "seedling transplant",
        "pollinator flower",
    ];

    public static string CustomerId(int index) => $"cust-{index:D5}";

    public static string CustomerName(int index) => $"Customer {index:D5}";

    public static string CustomerEmail(int index) => $"customer-{index:D5}{BenchmarkConstants.Http.EmailDomain}";

    public static int CustomerTier(int index) => index % 4;

    public static string CatalogId(int index) => $"item-{index:D5}";

    public static string CatalogCategory(int index) => $"category-{index % BenchmarkConstants.Query.Categories:D2}";

    public static int CatalogQuantity(int index) => (index * 37) % 500;

    /// <summary>
    /// Alternates per pass over the categories rather than per row, so the flag is independent of the category: every
    /// category holds the same number of active rows (a per-row parity would share the category's parity and leave
    /// every odd category with none).
    /// </summary>
    public static bool CatalogActive(int index) => (index / BenchmarkConstants.Query.Categories) % 2 == 0;

    public static string ArticleId(int index) => $"article-{index:D5}";

    /// <summary>A catalog description: a few sentences of vocabulary text, about 200 characters.</summary>
    public static IReadOnlyList<string> CatalogDescriptions(int count)
    {
        var random = new Random(BenchmarkConstants.Seed + 1);
        var descriptions = new string[count];
        for (var i = 0; i < count; i++) descriptions[i] = Words(random, 30);
        return descriptions;
    }

    /// <summary>Titles and bodies for the search corpus.</summary>
    public static IReadOnlyList<(string Title, string Body)> Articles(int count)
    {
        var random = new Random(BenchmarkConstants.Seed + 2);
        var articles = new (string, string)[count];
        for (var i = 0; i < count; i++)
        {
            articles[i] = (
                Words(random, BenchmarkConstants.Search.TitleWords),
                Words(random, BenchmarkConstants.Search.BodyWords));
        }

        return articles;
    }

    /// <summary>Unit-length vectors with uniformly random components, so cosine similarity is a plain dot product.</summary>
    public static float[][] UnitVectors(int count, int dimensions, int seedOffset)
    {
        var random = new Random(BenchmarkConstants.Seed + seedOffset);
        var vectors = new float[count][];
        for (var i = 0; i < count; i++)
        {
            var vector = new float[dimensions];
            double norm = 0;
            for (var d = 0; d < dimensions; d++)
            {
                var component = random.NextSingle() * 2f - 1f;
                vector[d] = component;
                norm += component * component;
            }

            var scale = (float)(1.0 / Math.Sqrt(norm));
            for (var d = 0; d < dimensions; d++) vector[d] *= scale;
            vectors[i] = vector;
        }

        return vectors;
    }

    public static string PassageId(int index) => $"passage-{index:D5}";

    private static string Words(Random random, int count)
    {
        var text = new StringBuilder(count * 8);
        for (var w = 0; w < count; w++)
        {
            if (w > 0) text.Append(' ');
            // Squaring a uniform draw skews toward low indexes: early words are common, late words are rare.
            var skewed = random.NextDouble();
            var index = (int)(skewed * skewed * Vocabulary.Length);
            text.Append(Vocabulary[Math.Min(index, Vocabulary.Length - 1)]);
        }

        return text.ToString();
    }
}
