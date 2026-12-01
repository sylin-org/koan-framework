using Koan.Web.Admin.Contracts;

namespace Koan.Web.Admin.Infrastructure;

/// <summary>
/// Projects the embedded outcome catalog against the module identities a host composed. A package is active when a
/// composed module identity equals its id, compared with and without the <c>Sylin.</c> package prefix. A recipe is
/// active when every required ingredient is satisfied, partial when some are, and available when none are.
/// </summary>
internal static class KoanStudioCapabilityProjector
{
    internal const string PackagePrefix = "Sylin.";
    internal const string InstallCommandPrefix = "dotnet add package ";
    internal const string RoleOne = "one";
    internal const string RoleOneOrMore = "one-or-more";
    internal const string CombineAll = "all";
    internal const string DataConnectorPrefix = "Koan.Data.Connector.";
    internal const string RecipePathFormat = "docs/recipes/{0}.md";
    internal const string AgentPromptFormat = "Add {0} to this application: follow {1}.";

    public static KoanStudioCapabilitiesResponse Project(KoanOutcomeCatalog catalog, IEnumerable<string> composedModules)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(composedModules);

        var activeModules = composedModules
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var activeIdentities = new HashSet<string>(
            activeModules.Select(Normalize),
            StringComparer.OrdinalIgnoreCase);

        var intents = catalog.Intents
            .Select(static intent => new KoanStudioCapabilityIntent(
                intent.Id,
                intent.Title,
                intent.Need,
                intent.Recipes,
                intent.DefaultStack,
                intent.AdditionalEngines))
            .ToArray();

        var recipes = catalog.Recipes
            .Select(recipe => ProjectRecipe(recipe, activeIdentities))
            .ToArray();

        return new KoanStudioCapabilitiesResponse(
            DateTimeOffset.UtcNow,
            catalog.IsAvailable,
            catalog.Problem,
            activeModules,
            intents,
            recipes);
    }

    /// <summary>True when the package id names a composed module identity (with or without the <c>Sylin.</c> prefix).</summary>
    internal static bool IsActive(string packageId, IReadOnlySet<string> activeIdentities)
        => !string.IsNullOrWhiteSpace(packageId) && activeIdentities.Contains(Normalize(packageId));

    private static KoanStudioCapabilityRecipe ProjectRecipe(
        KoanOutcomeCatalog.OutcomeRecipe recipe,
        IReadOnlySet<string> activeIdentities)
    {
        var packages = recipe.Packages
            .Select(id => new KoanStudioCapabilityPackage(id, IsActive(id, activeIdentities)))
            .ToArray();

        var required = recipe.Ingredients
            .Where(static ingredient => IsRequired(ingredient) && ingredient.Packages.Count > 0)
            .ToArray();

        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var satisfied = 0;
        foreach (var ingredient in required)
        {
            if (IsSatisfied(ingredient, activeIdentities))
            {
                satisfied++;
                continue;
            }

            if (string.Equals(ingredient.Combine, CombineAll, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var id in ingredient.Packages.Where(id => !IsActive(id, activeIdentities)))
                {
                    missing.Add(id);
                }
            }
            else
            {
                missing.Add(ingredient.Packages[0]);
            }
        }

        var status = required.Length == 0
            ? (packages.Any(static package => package.Active) ? KoanStudioCapabilityStatus.Active : KoanStudioCapabilityStatus.Available)
            : satisfied == required.Length
                ? KoanStudioCapabilityStatus.Active
                : (satisfied > 0 ? KoanStudioCapabilityStatus.Partial : KoanStudioCapabilityStatus.Available);

        var install = recipe.Install
            .Where(line => missing.Contains(InstallPackage(line)))
            .ToArray();

        var path = string.IsNullOrWhiteSpace(recipe.Path)
            ? string.Format(System.Globalization.CultureInfo.InvariantCulture, RecipePathFormat, recipe.Id)
            : recipe.Path;

        return new KoanStudioCapabilityRecipe(
            recipe.Id,
            recipe.Title,
            recipe.Domain,
            recipe.Intent,
            path,
            recipe.GetsYou,
            recipe.WorksIf,
            recipe.Costs,
            packages,
            status,
            install,
            string.Format(System.Globalization.CultureInfo.InvariantCulture, AgentPromptFormat, recipe.Title, path));
    }

    private static bool IsRequired(KoanOutcomeCatalog.OutcomeIngredient ingredient)
        => string.Equals(ingredient.Role, RoleOne, StringComparison.OrdinalIgnoreCase)
           || string.Equals(ingredient.Role, RoleOneOrMore, StringComparison.OrdinalIgnoreCase);

    private static bool IsSatisfied(KoanOutcomeCatalog.OutcomeIngredient ingredient, IReadOnlySet<string> activeIdentities)
    {
        if (string.Equals(ingredient.Combine, CombineAll, StringComparison.OrdinalIgnoreCase))
        {
            return ingredient.Packages.All(id => IsActive(id, activeIdentities));
        }

        if (ingredient.Packages.Any(id => IsActive(id, activeIdentities)))
        {
            return true;
        }

        // A free-text ingredient such as "any Koan Data connector (e.g. Sylin.Koan.Data.Connector.Sqlite)" names an
        // example, not the only choice: any composed Data connector satisfies it.
        return ingredient.Note is not null
               && ingredient.Packages.All(static id => Normalize(id).StartsWith(DataConnectorPrefix, StringComparison.OrdinalIgnoreCase))
               && activeIdentities.Any(static identity => identity.StartsWith(DataConnectorPrefix, StringComparison.OrdinalIgnoreCase));
    }

    private static string InstallPackage(string line)
        => line.StartsWith(InstallCommandPrefix, StringComparison.Ordinal)
            ? line[InstallCommandPrefix.Length..].Trim()
            : line.Trim();

    private static string Normalize(string identity)
    {
        var trimmed = identity.Trim();
        return trimmed.StartsWith(PackagePrefix, StringComparison.OrdinalIgnoreCase)
            ? trimmed[PackagePrefix.Length..]
            : trimmed;
    }
}
