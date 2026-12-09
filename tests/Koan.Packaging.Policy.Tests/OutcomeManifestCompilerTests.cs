using Koan.Packaging.Infrastructure;
using Koan.Packaging.Models;
using Koan.Packaging.Services;
using Xunit;

namespace Koan.Packaging.Policy.Tests;

public sealed class OutcomeManifestCompilerTests : IDisposable
{
    private const string Web = "Sylin.Koan.Web";
    private const string App = "Sylin.Koan.App";
    private const string Sqlite = "Sylin.Koan.Data.Connector.Sqlite";
    private const string Postgres = "Sylin.Koan.Data.Connector.Postgres";
    private const string DuckDb = "Sylin.Koan.Data.Connector.DuckDb";
    private const string DuckDbNative = "Sylin.Koan.Data.Connector.DuckDb.Native";
    private const string Cache = "Sylin.Koan.Cache";

    private static readonly string[] KnownPackages = [Web, App, Sqlite, Postgres, DuckDb, DuckDbNative, Cache];

    private readonly string root = Path.Combine(
        Path.GetTempPath(),
        "koan-outcome-manifest-tests",
        Guid.NewGuid().ToString("N"));

    public OutcomeManifestCompilerTests()
    {
        Directory.CreateDirectory(root);
        SeedClaims();
    }

    [Fact]
    public void ParsesSingleAnyAllAndFreeTextIngredientForms()
    {
        SeedRecipe("store", "store things", "data",
            "one | web bundle | Sylin.Koan.App",
            "one | entity store, user's choice | Sylin.Koan.Data.Connector.Sqlite, Sylin.Koan.Data.Connector.Postgres",
            "one | analytics engine | Sylin.Koan.Data.Connector.DuckDb + Sylin.Koan.Data.Connector.DuckDb.Native",
            "optional | durable rows | any Koan Data connector (e.g. Sylin.Koan.Data.Connector.Sqlite).",
            "a verified arm64 build | only win-x64 here | publish and test your own target");
        SeedIntents(("data", ["store"]));
        SeedQuickRouter("store");

        var recipe = Compile().Recipes.Single();

        Assert.Collection(
            recipe.Ingredients,
            single =>
            {
                Assert.Equal(PackagingConstants.Outcomes.RoleOne, single.Role);
                Assert.Equal(PackagingConstants.Outcomes.CombineSingle, single.Combine);
                Assert.Equal([App], single.Packages);
                Assert.Null(single.Note);
            },
            any =>
            {
                Assert.Equal(PackagingConstants.Outcomes.CombineAny, any.Combine);
                Assert.Equal([Sqlite, Postgres], any.Packages);
                Assert.Equal("entity store, user's choice", any.Provides);
            },
            all =>
            {
                Assert.Equal(PackagingConstants.Outcomes.CombineAll, all.Combine);
                Assert.Equal([DuckDb, DuckDbNative], all.Packages);
            },
            freeText =>
            {
                Assert.Equal(PackagingConstants.Outcomes.RoleOptional, freeText.Role);
                Assert.Equal(PackagingConstants.Outcomes.CombineAny, freeText.Combine);
                Assert.Equal([Sqlite], freeText.Packages);
                Assert.Equal("any Koan Data connector (e.g. Sylin.Koan.Data.Connector.Sqlite).", freeText.Note);
            },
            freeRole =>
            {
                Assert.Equal("a verified arm64 build", freeRole.Role);
                Assert.Empty(freeRole.Packages);
                Assert.Equal("publish and test your own target", freeRole.Note);
            });
        Assert.Equal([App, DuckDb, DuckDbNative, Postgres, Sqlite], recipe.Packages);
    }

    [Fact]
    public void ComposesInstallLinesDefaultStackAndAdditionalEngines()
    {
        SeedRecipe("store", "store things", "data",
            "one | web bundle | Sylin.Koan.App",
            "one-or-more | entity store, user's choice | Sylin.Koan.Data.Connector.Sqlite, Sylin.Koan.Data.Connector.Postgres",
            "one | analytics engine | Sylin.Koan.Data.Connector.DuckDb + Sylin.Koan.Data.Connector.DuckDb.Native",
            "one | the web layer again | Sylin.Koan.App",
            "optional | cache lookups | Sylin.Koan.Cache");
        SeedIntents(("data", ["store"]));
        SeedQuickRouter("store");

        var manifest = Compile();
        var recipe = manifest.Recipes.Single();
        var intent = manifest.Intents.Single();

        Assert.Equal(
            [
                "dotnet add package Sylin.Koan.App",
                "dotnet add package Sylin.Koan.Data.Connector.Sqlite",
                "dotnet add package Sylin.Koan.Data.Connector.DuckDb",
                "dotnet add package Sylin.Koan.Data.Connector.DuckDb.Native"
            ],
            recipe.Install);
        Assert.Equal([App, DuckDb, DuckDbNative, Sqlite], intent.DefaultStack);
        Assert.Equal([Cache, Postgres], intent.AdditionalEngines);
        Assert.Equal("data", recipe.Intent);
        Assert.Equal("docs/recipes/store.md", recipe.Path);
    }

    [Fact]
    public void ProjectsClaimsCitingTheRecipePackages()
    {
        SeedRecipe("store", "store things", "data",
            "one | web bundle | Sylin.Koan.App",
            "optional | cache | Sylin.Koan.Cache");
        SeedIntents(("data", ["store"]));
        SeedQuickRouter("store");

        Assert.Equal(["app-claim", "cache-claim"], Compile().Recipes.Single().Claims);
    }

    [Fact]
    public void RejectsUnknownPackageIds()
    {
        SeedRecipe("store", "store things", "data", "one | store | Sylin.Koan.Data.Connector.Missing");
        SeedIntents(("data", ["store"]));
        SeedQuickRouter("store");

        var error = Assert.Throws<InvalidOperationException>(Compile);

        Assert.Contains("Sylin.Koan.Data.Connector.Missing", error.Message, StringComparison.Ordinal);
        Assert.Contains("unknown package", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsUnknownPackageIdsMentionedInFreeText()
    {
        SeedRecipe("store", "store things", "data", "one | store | any connector (e.g. Sylin.Koan.Data.Connector.Missing)");
        SeedIntents(("data", ["store"]));
        SeedQuickRouter("store");

        var error = Assert.Throws<InvalidOperationException>(Compile);

        Assert.Contains("Sylin.Koan.Data.Connector.Missing", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsARecipeMissingFromEveryIntent()
    {
        SeedRecipe("store", "store things", "data", "one | web | Sylin.Koan.Web");
        SeedRecipe("cache", "cache things", "data", "one | cache | Sylin.Koan.Cache");
        SeedIntents(("data", ["store"]));
        SeedQuickRouter("store", "cache");

        var error = Assert.Throws<InvalidOperationException>(Compile);

        Assert.Contains("'cache' belongs to no intent", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAnIntentListingAMissingRecipe()
    {
        SeedRecipe("store", "store things", "data", "one | web | Sylin.Koan.Web");
        SeedIntents(("data", ["store", "ghost"]));
        SeedQuickRouter("store");

        var error = Assert.Throws<InvalidOperationException>(Compile);

        Assert.Contains("docs/recipes/ghost.md", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsDuplicateIntentMembership()
    {
        SeedRecipe("store", "store things", "data", "one | web | Sylin.Koan.Web");
        SeedIntents(("data", ["store"]), ("ops", ["store"]));
        SeedQuickRouter("store");

        var error = Assert.Throws<InvalidOperationException>(Compile);

        Assert.Contains("more than one intent", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsARecipeIdThatDiffersFromTheFileName()
    {
        SeedRecipe("store", "store things", "data", "one | web | Sylin.Koan.Web");
        var path = Path.Combine(root, "docs", "recipes", "store.md");
        File.WriteAllText(path, File.ReadAllText(path).Replace("recipe: store", "recipe: stored", StringComparison.Ordinal));
        SeedIntents(("data", ["store"]));
        SeedQuickRouter("store");

        var error = Assert.Throws<InvalidOperationException>(Compile);

        Assert.Contains("must equal the file name", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAQuickRouterThatDoesNotLinkEveryRecipe()
    {
        SeedRecipe("store", "store things", "data", "one | web | Sylin.Koan.Web");
        SeedRecipe("cache", "cache things", "data", "one | cache | Sylin.Koan.Cache");
        SeedIntents(("data", ["store", "cache"]));
        SeedQuickRouter("store");

        var error = Assert.Throws<InvalidOperationException>(Compile);

        Assert.Contains("does not link '../recipes/cache.md'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RejectsAQuickRouterThatLinksARecipeTwice()
    {
        SeedRecipe("store", "store things", "data", "one | web | Sylin.Koan.Web");
        SeedIntents(("data", ["store"]));
        SeedQuickRouter("store", "store");

        var error = Assert.Throws<InvalidOperationException>(Compile);

        Assert.Contains("2 times", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void IgnoresRecipeLinksOutsideTheQuickRouterSection()
    {
        SeedRecipe("store", "store things", "data", "one | web | Sylin.Koan.Web");
        SeedIntents(("data", ["store"]));
        Seed(PackagingConstants.Outcomes.CapabilityMapPath, string.Join("\n",
            "# Capability map",
            "",
            "## Outcome Quick-Router (Start Here)",
            "",
            "### Store",
            "",
            "- [Store](../recipes/store.md)",
            "",
            "## Data",
            "",
            "- [Store again](../recipes/store.md)",
            ""));

        Assert.Single(Compile().Recipes);
    }

    [Fact]
    public void RejectsAMissingQuickRouterSection()
    {
        SeedRecipe("store", "store things", "data", "one | web | Sylin.Koan.Web");
        SeedIntents(("data", ["store"]));
        Seed(PackagingConstants.Outcomes.CapabilityMapPath, "# Capability map\n\n- [Store](../recipes/store.md)\n");

        var error = Assert.Throws<InvalidOperationException>(Compile);

        Assert.Contains("Outcome Quick-Router", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OrdersRecipesByIntentThenIntentOrderAndSerializesDeterministically()
    {
        SeedRecipe("alpha", "alpha", "data", "one | web | Sylin.Koan.Web");
        SeedRecipe("beta", "beta", "data", "one | cache | Sylin.Koan.Cache");
        SeedRecipe("gamma", "gamma", "ops", "one | app | Sylin.Koan.App");
        SeedIntents(("ops", ["gamma"]), ("data", ["beta", "alpha"]));
        SeedQuickRouter("alpha", "beta", "gamma");

        var first = OutcomeManifestCompiler.ToJson(Compile());
        var second = OutcomeManifestCompiler.ToJson(Compile());
        var manifest = Compile();

        Assert.Equal(first, second);
        Assert.Equal(["ops", "data"], manifest.Intents.Select(intent => intent.Id));
        Assert.Equal(["gamma", "beta", "alpha"], manifest.Recipes.Select(recipe => recipe.Id));
        Assert.DoesNotContain("\r", first, StringComparison.Ordinal);
        Assert.EndsWith("}\n", first, StringComparison.Ordinal);
        Assert.StartsWith("{\n  \"schema\": 1,\n  \"sources\": [\n    \"docs/recipes\",", first, StringComparison.Ordinal);
        Assert.DoesNotContain("\"note\"", first, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadsByteOrderMarkedCrlfRecipesAndSkipsTheIndex()
    {
        SeedRecipe("store", "store things", "data", "one | web | Sylin.Koan.Web");
        var path = Path.Combine(root, "docs", "recipes", "store.md");
        var crlf = File.ReadAllText(path).Replace("\n", "\r\n", StringComparison.Ordinal);
        File.WriteAllText(path, crlf, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        Seed("docs/recipes/index.md", "---\ntype: REFERENCE\n---\n# Recipes\n");
        SeedIntents(("data", ["store"]));
        SeedQuickRouter("store");

        var recipe = Compile().Recipes.Single();

        Assert.Equal("store", recipe.Id);
        Assert.Equal("Get store things done: \"quoted\".", recipe.GetsYou);
    }

    [Fact]
    public void CheckDetectsAStaleGeneratedManifest()
    {
        SeedRecipe("store", "store things", "data", "one | web | Sylin.Koan.Web");
        SeedIntents(("data", ["store"]));
        SeedQuickRouter("store");
        var current = OutcomeManifestCompiler.ToJson(Compile());
        var verifier = new GeneratedOutputVerifier(root);

        Seed(PackagingConstants.Outcomes.GeneratedPath, current.Replace("\n", "\r\n", StringComparison.Ordinal));
        verifier.RequireMatch(
            PackagingConstants.Outcomes.GeneratedPath,
            current,
            PackagingConstants.Outcomes.RegenerateCommand);

        Seed(PackagingConstants.Outcomes.GeneratedPath, current.Replace("store things", "stale things", StringComparison.Ordinal));
        var error = Assert.Throws<InvalidOperationException>(() => verifier.RequireMatch(
            PackagingConstants.Outcomes.GeneratedPath,
            current,
            PackagingConstants.Outcomes.RegenerateCommand));

        Assert.Contains(PackagingConstants.Outcomes.GeneratedPath, error.Message, StringComparison.Ordinal);
        Assert.Contains("stale", error.Message, StringComparison.Ordinal);
        Assert.Contains("-- outcomes --output docs/reference/outcomes.json", error.Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        GC.SuppressFinalize(this);
    }

    private OutcomeManifest Compile() => new OutcomeManifestCompiler(root).Compile(KnownPackages);

    private void SeedRecipe(string id, string title, string domain, params string[] ingredients)
    {
        var lines = new List<string>
        {
            "---",
            "type: RECIPE",
            $"recipe: {id}",
            $"title: \"{title}\"",
            $"domain: {domain}",
            "validation:",
            "  status: passed",
            "  scope: a nested block the parser skips",
            $"gets_you: \"Get {title} done: \\\"quoted\\\".\"",
            "works_if: 'You need it, and it''s simple.'",
            "costs: \"Nothing extra.\"",
            "ingredients:"
        };
        lines.AddRange(ingredients.Select(ingredient => $"  - \"{ingredient}\""));
        lines.Add("---");
        lines.Add("");
        lines.Add($"# {title}");
        lines.Add("");
        Seed($"docs/recipes/{id}.md", string.Join("\n", lines));
    }

    private void SeedIntents(params (string Id, string[] Recipes)[] intents)
    {
        var entries = intents.Select(intent =>
            $$"""
                {
                  "id": "{{intent.Id}}",
                  "title": "{{intent.Id}} title",
                  "need": "I want {{intent.Id}}.",
                  "recipes": [{{string.Join(", ", intent.Recipes.Select(recipe => $"\"{recipe}\""))}}]
                }
            """);
        Seed(PackagingConstants.Outcomes.IntentsPath, $$"""
            {
              "schema": 1,
              "intents": [
            {{string.Join(",\n", entries)}}
              ]
            }
            """);
    }

    private void SeedQuickRouter(params string[] recipes)
    {
        var lines = new List<string> { "# Capability map", "", "## Outcome Quick-Router (Start Here)", "" };
        lines.AddRange(recipes.Select(recipe => $"- [{recipe}](../recipes/{recipe}.md)"));
        lines.Add("");
        lines.Add("## Existing rows");
        lines.Add("");
        Seed(PackagingConstants.Outcomes.CapabilityMapPath, string.Join("\n", lines));
    }

    private void SeedClaims() => Seed(PackagingConstants.ProductSurface.ClaimsPath, """
        {
          "schemaVersion": 1,
          "claims": [
            {
              "id": "cache-claim",
              "title": "Cache",
              "summary": "Cache.",
              "maturity": "verified",
              "packages": ["Sylin.Koan.Cache"],
              "documentation": [],
              "evidence": []
            },
            {
              "id": "app-claim",
              "title": "App",
              "summary": "App.",
              "maturity": "verified",
              "packages": ["Sylin.Koan.App", "Sylin.Koan.Web"],
              "documentation": [],
              "evidence": []
            }
          ]
        }
        """);

    private void Seed(string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
