using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Filtering.Tests.Specs;

/// <summary>
/// Seeded adversarial input for the JSON filter parser. The contract is fail loud and typed: any text either parses
/// to a filter that evaluates without throwing, or is refused with <see cref="FilterParseException"/> or
/// <see cref="InvalidFilterFieldException"/> (both 400 in the web layer). Any other exception type is a 500 from
/// text a caller controls. The seed is fixed so a failure reproduces; the corpus is mutated by deleting, inserting,
/// swapping and duplicating characters, and by building random nested documents.
/// </summary>
public sealed class FilterParserFuzzSpecs
{
    private const int Seed = 20261209;
    private const int Rounds = 4000;

    private static readonly string[] Corpus =
    {
        "{ \"Games\": { \"$in\": [\"ffxiv\", \"wow\"] } }",
        "{ \"Level\": { \"$between\": [5, 20] }, \"Name\": \"Le*\" }",
        "{ \"$or\": [ { \"Score\": null }, { \"Score\": { \"$gte\": 100 } } ] }",
        "{ \"$nor\": [ { \"Region\": \"EU\" } ], \"Tags\": { \"$size\": 1 } }",
        "{ \"$not\": { \"Name\": { \"$ne\": \"Max\" } }, \"$options\": { \"ignoreCase\": true } }",
        "{ 'Name': 'Leo' }",
        "{ \"Games\": { \"$all\": [\"wow\"] }, \"Level\": { \"$nin\": [1, 2, 3] } }",
    };

    private static readonly string[] Tokens =
    {
        "{", "}", "[", "]", "\"", "'", ":", ",", "$and", "$or", "$not", "$nor", "$in", "$nin", "$all", "$size",
        "$between", "$exists", "$like", "$options", "$eq", "$gt", "$unknown", "Name", "Level", "Score", "Region",
        "Games", "Tags", "Missing", ".", "..", "Games.Name", "null", "true", "-1", "1e999", "0", "9223372036854775808",
        "*", "%", "\\", "\\u0000", "\u2028", " ", "\n",
    };

    [Fact]
    public void Mutated_filters_parse_or_are_refused_with_a_typed_error()
    {
        var random = new Random(Seed);
        for (var round = 0; round < Rounds; round++)
        {
            var text = Mutate(Corpus[random.Next(Corpus.Length)], random);
            AssertTypedOutcome(text);
        }
    }

    [Fact]
    public void Random_token_soup_parses_or_is_refused_with_a_typed_error()
    {
        var random = new Random(Seed + 1);
        for (var round = 0; round < Rounds; round++)
        {
            var count = random.Next(1, 24);
            var text = string.Concat(Enumerable.Range(0, count).Select(_ => Tokens[random.Next(Tokens.Length)]));
            AssertTypedOutcome(text);
        }
    }

    [Fact]
    public void Random_nested_documents_parse_or_are_refused_with_a_typed_error()
    {
        var random = new Random(Seed + 2);
        for (var round = 0; round < Rounds; round++)
            AssertTypedOutcome(Nested(random, random.Next(1, 8)));
    }

    [Fact]
    public void Deeply_nested_filters_are_refused_with_a_typed_error_not_a_stack_overflow()
    {
        var depth = 5000;
        var text = string.Concat(Enumerable.Repeat("{\"$not\":", depth)) + "{}" + new string('}', depth);

        AssertTypedOutcome(text);
    }

    private static void AssertTypedOutcome(string text)
    {
        Filter filter;
        try
        {
            filter = JsonFilterParser.Parse<Gamer>(text);
        }
        catch (Exception ex) when (ex is FilterParseException or InvalidFilterFieldException)
        {
            return;
        }
        catch (Exception ex)
        {
            throw new Xunit.Sdk.XunitException($"Filter text {Describe(text)} threw {ex.GetType().Name}, not a typed refusal: {ex.Message}");
        }

        var evaluate = () =>
        {
            var predicate = InMemoryFilterEvaluator.Compile<Gamer>(filter);
            predicate(new Gamer { Id = "g", Name = "Leo", Level = 10, Games = new() { "wow" } });
            predicate(new Gamer { Id = "h", Name = "", Score = null, Games = new(), Tags = new[] { "a" } });
        };
        try
        {
            evaluate();
        }
        catch (Exception ex)
        {
            throw new Xunit.Sdk.XunitException($"A filter that parsed must evaluate: {Describe(text)} threw {ex.GetType().Name}: {ex.Message}");
        }
    }

    [Theory]
    [InlineData("{\"Games\":{\"$gt\":\"a\"}}")]
    [InlineData("{\"Games\":{\"$gte\":\"a\"}}")]
    [InlineData("{\"Games\":{\"$lt\":\"a\"}}")]
    [InlineData("{\"Games\":{\"$lte\":\"a\"}}")]
    [InlineData("{\"Games\":{\"$between\":[\"a\",\"b\"]}}")]
    [InlineData("{\"Tags\":{\"$gt\":\"a\"}}")]
    public void A_range_operator_on_a_collection_field_is_refused_at_parse(string json)
    {
        var act = () => JsonFilterParser.Parse<Gamer>(json);

        act.Should().Throw<FilterParseException>().WithMessage("*collection field*");
    }

    private static string Describe(string text) => text.Length > 200 ? text[..200] + "..." : text;

    private static string Mutate(string source, Random random)
    {
        var chars = new List<char>(source);
        for (var edits = random.Next(1, 6); edits > 0; edits--)
        {
            var at = chars.Count == 0 ? 0 : random.Next(chars.Count);
            switch (random.Next(4))
            {
                case 0 when chars.Count > 0:
                    chars.RemoveAt(at);
                    break;
                case 1:
                    chars.InsertRange(at, Tokens[random.Next(Tokens.Length)]);
                    break;
                case 2 when chars.Count > 1:
                    var other = random.Next(chars.Count);
                    (chars[at], chars[other]) = (chars[other], chars[at]);
                    break;
                case 3 when chars.Count > 0:
                    chars.InsertRange(at, chars.Skip(at).Take(random.Next(1, 8)).ToArray());
                    break;
            }
        }
        return new string(chars.ToArray());
    }

    private static string Nested(Random random, int depth)
    {
        if (depth == 0) return Value(random);
        var key = random.Next(3) switch
        {
            0 => Tokens[random.Next(Tokens.Length)],
            1 => new[] { "Name", "Level", "Score", "Region", "Games", "Tags" }[random.Next(6)],
            _ => new[] { "$and", "$or", "$nor", "$not", "$in", "$nin", "$all", "$size", "$between", "$gt", "$options" }[random.Next(11)],
        };
        var inner = Nested(random, depth - 1);
        var wrapped = random.Next(3) switch
        {
            0 => inner,
            1 => "[" + inner + "," + Value(random) + "]",
            _ => "{" + "\"" + new[] { "$eq", "$in", "$gte", "$size", "$exists" }[random.Next(5)] + "\":" + inner + "}",
        };
        return "{\"" + key.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\":" + wrapped + "}";
    }

    private static string Value(Random random) => random.Next(7) switch
    {
        0 => "null",
        1 => "true",
        2 => random.Next(-5, 500).ToString(System.Globalization.CultureInfo.InvariantCulture),
        3 => "\"Leo\"",
        4 => "\"*e*\"",
        5 => "[]",
        _ => "{}",
    };
}
