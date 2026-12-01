using System.Text.Json.Serialization;
using Koan.Packaging.Infrastructure;

namespace Koan.Packaging.Models;

internal sealed class OutcomeIntentsInput
{
    [JsonRequired]
    public int Schema { get; init; }
    public List<OutcomeIntentInput> Intents { get; init; } = [];
}

internal sealed record OutcomeIntentInput
{
    public string? Id { get; init; }
    public string? Title { get; init; }
    public string? Need { get; init; }
    public List<string> Recipes { get; init; } = [];
}

internal sealed record RecipeFrontmatter(
    IReadOnlyDictionary<string, string> Scalars,
    IReadOnlyList<string> Ingredients);

internal sealed class OutcomeManifest
{
    public int Schema { get; init; } = PackagingConstants.Outcomes.Schema;
    public IReadOnlyList<string> Sources { get; init; } = PackagingConstants.Outcomes.Sources;
    public IReadOnlyList<OutcomeIntent> Intents { get; init; } = [];
    public IReadOnlyList<OutcomeRecipe> Recipes { get; init; } = [];
}

internal sealed record OutcomeIntent(
    string Id,
    string Title,
    string Need,
    IReadOnlyList<string> Recipes,
    IReadOnlyList<string> DefaultStack,
    IReadOnlyList<string> AdditionalEngines);

internal sealed record OutcomeRecipe(
    string Id,
    string Title,
    string Domain,
    string Intent,
    string Path,
    string GetsYou,
    string WorksIf,
    string Costs,
    IReadOnlyList<OutcomeIngredient> Ingredients,
    IReadOnlyList<string> Packages,
    IReadOnlyList<string> Claims,
    IReadOnlyList<string> Install);

internal sealed record OutcomeIngredient(
    string Role,
    string Provides,
    IReadOnlyList<string> Packages,
    string Combine,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note);
