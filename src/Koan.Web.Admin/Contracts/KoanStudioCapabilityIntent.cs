namespace Koan.Web.Admin.Contracts;

/// <summary>One outcome intent: a plain-English need and the recipes that satisfy it.</summary>
/// <param name="Id">The stable intent id.</param>
/// <param name="Title">The intent title.</param>
/// <param name="Need">The need, in one plain-English sentence.</param>
/// <param name="Recipes">The recipe ids that belong to this intent, in catalog order.</param>
/// <param name="DefaultStack">The recommended default packages (first alternative of every required ingredient).</param>
/// <param name="AdditionalEngines">The other supported packages (remaining alternatives and optional ingredients).</param>
public sealed record KoanStudioCapabilityIntent(
    string Id,
    string Title,
    string Need,
    IReadOnlyList<string> Recipes,
    IReadOnlyList<string> DefaultStack,
    IReadOnlyList<string> AdditionalEngines);
