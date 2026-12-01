namespace Koan.Web.Admin.Contracts;

/// <summary>
/// The Development Studio "Capabilities &amp; Needs" projection: the module identities this host composed, and every
/// outcome intent and recipe from the embedded <c>docs/reference/outcomes.json</c> catalog with its status on this
/// host. It carries catalog text and module identities only: never configuration values, connection strings or secrets.
/// </summary>
/// <param name="CapturedAtUtc">When the projection was computed.</param>
/// <param name="CatalogAvailable">False when the outcome catalog was not embedded or could not be read.</param>
/// <param name="CatalogProblem">Why the catalog is unavailable, with the correction; null when it is available.</param>
/// <param name="ActiveModules">The module identities this host composed, sorted.</param>
/// <param name="Intents">The outcome intents in catalog order.</param>
/// <param name="Recipes">The recipes in catalog order (by intent, then file order within the intent).</param>
public sealed record KoanStudioCapabilitiesResponse(
    DateTimeOffset CapturedAtUtc,
    bool CatalogAvailable,
    string? CatalogProblem,
    IReadOnlyList<string> ActiveModules,
    IReadOnlyList<KoanStudioCapabilityIntent> Intents,
    IReadOnlyList<KoanStudioCapabilityRecipe> Recipes);
