using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Koan.Packaging.Infrastructure;
using Koan.Packaging.Models;

namespace Koan.Packaging.Services;

/// <summary>
/// Compiles <c>docs/reference/outcomes.json</c>: the outcome-first router from plain-English needs
/// (<c>product/outcome-intents.json</c>) to recipes (<c>docs/recipes/*.md</c>), their packages, product
/// claims, and install lines. Every cited package must exist in the evaluated package inventory.
/// </summary>
internal sealed partial class OutcomeManifestCompiler(string repositoryRoot)
{
    private const char MarkdownHeadingMarker = '#';
    private const char MarkdownHeadingSpace = ' ';

    private static readonly JsonSerializerOptions InputJsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true
    };

    private static readonly JsonSerializerOptions OutputJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = PackagingConstants.Outcomes.NewLine,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public OutcomeManifest Compile(IReadOnlyCollection<string> knownPackageIds)
    {
        var known = knownPackageIds.ToHashSet(StringComparer.Ordinal);
        var errors = new List<string>();
        var recipes = ReadRecipes(known, errors);
        var intents = ReadIntents(errors);
        var claimsByPackage = ReadClaims(errors);
        ValidateMembership(recipes, intents, errors);
        ValidateQuickRouter(recipes, errors);

        if (errors.Count > 0)
        {
            throw new InvalidOperationException(
                $"Outcome manifest validation failed with {errors.Count} error(s):" + Environment.NewLine +
                string.Join(Environment.NewLine, errors.Select(error => "  - " + error)));
        }

        var recipeById = recipes.ToDictionary(recipe => recipe.Id, StringComparer.Ordinal);
        var outputIntents = new List<OutcomeIntent>();
        var outputRecipes = new List<OutcomeRecipe>();
        foreach (var intent in intents)
        {
            var members = intent.Recipes.Select(id => recipeById[id]).ToArray();
            var defaultStack = new SortedSet<string>(StringComparer.Ordinal);
            var additional = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var ingredient in members.SelectMany(recipe => recipe.Ingredients))
            {
                if (RecipeFrontmatterParser.IsRequiredRole(ingredient.Role))
                {
                    if (ingredient.Combine == PackagingConstants.Outcomes.CombineAll)
                    {
                        defaultStack.UnionWith(ingredient.Packages);
                    }
                    else if (ingredient.Packages.Count > 0)
                    {
                        defaultStack.Add(ingredient.Packages[0]);
                        additional.UnionWith(ingredient.Packages.Skip(1));
                    }
                }
                else if (ingredient.Role == PackagingConstants.Outcomes.RoleOptional)
                {
                    additional.UnionWith(ingredient.Packages);
                }
            }

            additional.ExceptWith(defaultStack);
            outputIntents.Add(new OutcomeIntent(
                intent.Id!,
                intent.Title!,
                intent.Need!,
                intent.Recipes.ToArray(),
                defaultStack.ToArray(),
                additional.ToArray()));
            outputRecipes.AddRange(members.Select(recipe => BuildRecipe(recipe, intent.Id!, claimsByPackage)));
        }

        return new OutcomeManifest
        {
            Intents = outputIntents,
            Recipes = outputRecipes
        };
    }

    public static string ToJson(OutcomeManifest manifest) =>
        JsonSerializer.Serialize(manifest, OutputJsonOptions) + PackagingConstants.Outcomes.NewLine;

    private static OutcomeRecipe BuildRecipe(
        RecipeSource recipe,
        string intentId,
        IReadOnlyDictionary<string, IReadOnlyList<string>> claimsByPackage)
    {
        var packages = recipe.Ingredients
            .SelectMany(ingredient => ingredient.Packages)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var claims = packages
            .SelectMany(package => claimsByPackage.GetValueOrDefault(package) ?? [])
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        var install = new List<string>();
        foreach (var ingredient in recipe.Ingredients.Where(item => RecipeFrontmatterParser.IsRequiredRole(item.Role)))
        {
            var selected = ingredient.Combine == PackagingConstants.Outcomes.CombineAll
                ? ingredient.Packages
                : ingredient.Packages.Take(1);
            foreach (var package in selected)
            {
                var line = PackagingConstants.Outcomes.InstallPrefix + package;
                if (!install.Contains(line, StringComparer.Ordinal)) install.Add(line);
            }
        }

        return new OutcomeRecipe(
            recipe.Id,
            recipe.Title,
            recipe.Domain,
            intentId,
            RecipePath(recipe.Id),
            recipe.GetsYou,
            recipe.WorksIf,
            recipe.Costs,
            recipe.Ingredients,
            packages,
            claims,
            install);
    }

    private List<RecipeSource> ReadRecipes(IReadOnlySet<string> known, List<string> errors)
    {
        var directory = Path.Combine(repositoryRoot, PackagingConstants.Outcomes.RecipesDirectory);
        if (!Directory.Exists(directory))
        {
            errors.Add($"Recipe directory '{PackagingConstants.Outcomes.RecipesDirectory}' is missing.");
            return [];
        }

        var files = Directory.EnumerateFiles(directory, PackagingConstants.Outcomes.RecipeSearchPattern, SearchOption.TopDirectoryOnly)
            .Where(file => !string.Equals(
                Path.GetFileNameWithoutExtension(file),
                PackagingConstants.Outcomes.RecipesIndexName,
                StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => Path.GetFileName(file), StringComparer.Ordinal)
            .ToArray();

        var recipes = new List<RecipeSource>();
        foreach (var file in files)
        {
            var id = Path.GetFileNameWithoutExtension(file);
            var relative = RecipePath(id);
            RecipeFrontmatter frontmatter;
            try
            {
                frontmatter = RecipeFrontmatterParser.Parse(File.ReadAllText(file));
            }
            catch (InvalidOperationException error)
            {
                errors.Add($"{relative}: {error.Message}");
                recipes.Add(new RecipeSource(id, id, string.Empty, string.Empty, string.Empty, string.Empty, []));
                continue;
            }

            foreach (var key in PackagingConstants.Outcomes.RequiredScalarKeys)
            {
                if (string.IsNullOrWhiteSpace(frontmatter.Scalars.GetValueOrDefault(key)))
                {
                    errors.Add($"{relative}: frontmatter key '{key}' is required.");
                }
            }

            var declaredId = Scalar(frontmatter, PackagingConstants.Outcomes.RecipeKey);
            if (declaredId.Length > 0 && !string.Equals(declaredId, id, StringComparison.Ordinal))
            {
                errors.Add($"{relative}: recipe id '{declaredId}' must equal the file name '{id}'.");
            }

            if (frontmatter.Ingredients.Count == 0)
            {
                errors.Add($"{relative}: at least one ingredient is required.");
            }

            var ingredients = new List<OutcomeIngredient>();
            for (var index = 0; index < frontmatter.Ingredients.Count; index++)
            {
                OutcomeIngredient ingredient;
                try
                {
                    ingredient = RecipeFrontmatterParser.ParseIngredient(frontmatter.Ingredients[index]);
                }
                catch (InvalidOperationException error)
                {
                    errors.Add($"{relative}: ingredient {index + 1}: {error.Message}");
                    continue;
                }

                foreach (var package in ingredient.Packages.Where(package => !known.Contains(package)))
                {
                    errors.Add(
                        $"{relative}: ingredient {index + 1} cites unknown package '{package}'. Every Sylin.Koan.* id " +
                        "must be a packable package in the evaluated repository inventory.");
                }

                ingredients.Add(ingredient);
            }

            recipes.Add(new RecipeSource(
                id,
                Scalar(frontmatter, PackagingConstants.Outcomes.TitleKey),
                Scalar(frontmatter, PackagingConstants.Outcomes.DomainKey),
                Scalar(frontmatter, PackagingConstants.Outcomes.GetsYouKey),
                Scalar(frontmatter, PackagingConstants.Outcomes.WorksIfKey),
                Scalar(frontmatter, PackagingConstants.Outcomes.CostsKey),
                ingredients));
        }

        if (files.Length == 0)
        {
            errors.Add($"Recipe directory '{PackagingConstants.Outcomes.RecipesDirectory}' contains no recipes.");
        }

        return recipes;
    }

    private IReadOnlyList<OutcomeIntentInput> ReadIntents(List<string> errors)
    {
        var path = Path.Combine(repositoryRoot, PackagingConstants.Outcomes.IntentsPath);
        if (!File.Exists(path))
        {
            errors.Add($"Outcome intents are missing at '{PackagingConstants.Outcomes.IntentsPath}'.");
            return [];
        }

        OutcomeIntentsInput? source;
        try
        {
            source = JsonSerializer.Deserialize<OutcomeIntentsInput>(File.ReadAllText(path), InputJsonOptions);
        }
        catch (JsonException error)
        {
            errors.Add($"{PackagingConstants.Outcomes.IntentsPath}: {error.Message}");
            return [];
        }

        if (source is null)
        {
            errors.Add($"{PackagingConstants.Outcomes.IntentsPath} is empty.");
            return [];
        }

        if (source.Schema != PackagingConstants.Outcomes.IntentsSchema)
        {
            errors.Add(
                $"{PackagingConstants.Outcomes.IntentsPath}: schema {source.Schema} is unsupported; expected " +
                $"{PackagingConstants.Outcomes.IntentsSchema}.");
        }

        if (source.Intents.Count == 0)
        {
            errors.Add($"{PackagingConstants.Outcomes.IntentsPath}: at least one intent is required.");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < source.Intents.Count; index++)
        {
            var intent = source.Intents[index];
            var label = string.IsNullOrWhiteSpace(intent.Id) ? $"intent {index + 1}" : $"intent '{intent.Id}'";
            if (string.IsNullOrWhiteSpace(intent.Id)) errors.Add($"{PackagingConstants.Outcomes.IntentsPath}: {label} has no id.");
            else if (!ids.Add(intent.Id)) errors.Add($"{PackagingConstants.Outcomes.IntentsPath}: {label} is declared more than once.");
            if (string.IsNullOrWhiteSpace(intent.Title)) errors.Add($"{PackagingConstants.Outcomes.IntentsPath}: {label} has no title.");
            if (string.IsNullOrWhiteSpace(intent.Need)) errors.Add($"{PackagingConstants.Outcomes.IntentsPath}: {label} has no need sentence.");
            if (intent.Recipes.Count == 0) errors.Add($"{PackagingConstants.Outcomes.IntentsPath}: {label} lists no recipes.");
        }

        return source.Intents;
    }

    private IReadOnlyDictionary<string, IReadOnlyList<string>> ReadClaims(List<string> errors)
    {
        var path = Path.Combine(repositoryRoot, PackagingConstants.ProductSurface.ClaimsPath);
        if (!File.Exists(path))
        {
            errors.Add($"Product claims are missing at '{PackagingConstants.ProductSurface.ClaimsPath}'.");
            return new Dictionary<string, IReadOnlyList<string>>();
        }

        ProductClaims? source;
        try
        {
            source = JsonSerializer.Deserialize<ProductClaims>(File.ReadAllText(path), InputJsonOptions);
        }
        catch (JsonException error)
        {
            errors.Add($"{PackagingConstants.ProductSurface.ClaimsPath}: {error.Message}");
            return new Dictionary<string, IReadOnlyList<string>>();
        }

        if (source is null)
        {
            errors.Add($"{PackagingConstants.ProductSurface.ClaimsPath} is empty.");
            return new Dictionary<string, IReadOnlyList<string>>();
        }

        return source.Claims
            .Where(claim => !string.IsNullOrWhiteSpace(claim.Id))
            .SelectMany(claim => claim.Packages
                .Where(package => !string.IsNullOrWhiteSpace(package))
                .Select(package => (Package: package.Trim(), ClaimId: claim.Id.Trim())))
            .GroupBy(pair => pair.Package, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<string>)group.Select(pair => pair.ClaimId)
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .ToArray(),
                StringComparer.OrdinalIgnoreCase);
    }

    private static void ValidateMembership(
        IReadOnlyList<RecipeSource> recipes,
        IReadOnlyList<OutcomeIntentInput> intents,
        List<string> errors)
    {
        var recipeIds = recipes.Select(recipe => recipe.Id).ToHashSet(StringComparer.Ordinal);
        var membership = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var intent in intents.Where(item => !string.IsNullOrWhiteSpace(item.Id)))
        {
            foreach (var recipeId in intent.Recipes)
            {
                if (!recipeIds.Contains(recipeId))
                {
                    errors.Add(
                        $"{PackagingConstants.Outcomes.IntentsPath}: intent '{intent.Id}' lists recipe '{recipeId}', " +
                        $"but '{RecipePath(recipeId)}' does not exist.");
                }
                else if (membership.TryGetValue(recipeId, out var owner)
                         && string.Equals(owner, intent.Id, StringComparison.Ordinal))
                {
                    errors.Add(
                        $"{PackagingConstants.Outcomes.IntentsPath}: intent '{intent.Id}' lists recipe '{recipeId}' " +
                        "more than once; every recipe belongs to exactly one intent.");
                }
                else if (!membership.TryAdd(recipeId, intent.Id!))
                {
                    errors.Add(
                        $"{PackagingConstants.Outcomes.IntentsPath}: recipe '{recipeId}' appears in more than one intent " +
                        $"('{membership[recipeId]}' and '{intent.Id}'); every recipe belongs to exactly one intent.");
                }
            }
        }

        foreach (var recipe in recipes.Where(recipe => !membership.ContainsKey(recipe.Id)))
        {
            errors.Add(
                $"{RecipePath(recipe.Id)}: recipe '{recipe.Id}' belongs to no intent in " +
                $"'{PackagingConstants.Outcomes.IntentsPath}'; every recipe belongs to exactly one intent.");
        }
    }

    private void ValidateQuickRouter(IReadOnlyList<RecipeSource> recipes, List<string> errors)
    {
        var path = Path.Combine(repositoryRoot, PackagingConstants.Outcomes.CapabilityMapPath);
        if (!File.Exists(path))
        {
            errors.Add($"Capability map is missing at '{PackagingConstants.Outcomes.CapabilityMapPath}'.");
            return;
        }

        var lines = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var start = Array.FindIndex(lines, line =>
            HeadingLevel(line) > 0 &&
            line.Contains(PackagingConstants.Outcomes.QuickRouterHeading, StringComparison.Ordinal));
        if (start < 0)
        {
            errors.Add(
                $"{PackagingConstants.Outcomes.CapabilityMapPath}: no '{PackagingConstants.Outcomes.QuickRouterHeading}' " +
                "section exists; add it and link every recipe exactly once.");
            return;
        }

        var level = HeadingLevel(lines[start]);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = start + 1; index < lines.Length; index++)
        {
            var heading = HeadingLevel(lines[index]);
            if (heading > 0 && heading <= level) break;
            foreach (Match match in RecipeLink().Matches(lines[index]))
            {
                var id = match.Groups["id"].Value;
                counts[id] = counts.GetValueOrDefault(id) + 1;
            }
        }

        var recipeIds = recipes.Select(recipe => recipe.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var recipe in recipes)
        {
            var count = counts.GetValueOrDefault(recipe.Id);
            if (count == 0)
            {
                errors.Add(
                    $"{PackagingConstants.Outcomes.CapabilityMapPath}: the {PackagingConstants.Outcomes.QuickRouterHeading} " +
                    $"does not link '../recipes/{recipe.Id}.md'.");
            }
            else if (count > 1)
            {
                errors.Add(
                    $"{PackagingConstants.Outcomes.CapabilityMapPath}: the {PackagingConstants.Outcomes.QuickRouterHeading} " +
                    $"links '../recipes/{recipe.Id}.md' {count} times; link each recipe exactly once.");
            }
        }

        foreach (var unknown in counts.Keys
            .Where(id => !recipeIds.Contains(id) &&
                !string.Equals(id, PackagingConstants.Outcomes.RecipesIndexName, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal))
        {
            errors.Add(
                $"{PackagingConstants.Outcomes.CapabilityMapPath}: the {PackagingConstants.Outcomes.QuickRouterHeading} " +
                $"links '../recipes/{unknown}.md', which does not exist.");
        }
    }

    private static int HeadingLevel(string line)
    {
        var level = 0;
        while (level < line.Length && line[level] == MarkdownHeadingMarker) level++;
        return level > 0 && level < line.Length && line[level] == MarkdownHeadingSpace ? level : 0;
    }

    private static string Scalar(RecipeFrontmatter frontmatter, string key) =>
        frontmatter.Scalars.GetValueOrDefault(key)?.Trim() ?? string.Empty;

    private static string RecipePath(string id) =>
        $"{PackagingConstants.Outcomes.RecipesDirectory}/{id}{PackagingConstants.Outcomes.RecipeExtension}";

    [GeneratedRegex(@"\]\(\.\./recipes/(?<id>[A-Za-z0-9-]+)\.md(?:#[^)]*)?\)", RegexOptions.CultureInvariant)]
    private static partial Regex RecipeLink();

    private sealed record RecipeSource(
        string Id,
        string Title,
        string Domain,
        string GetsYou,
        string WorksIf,
        string Costs,
        IReadOnlyList<OutcomeIngredient> Ingredients);
}
