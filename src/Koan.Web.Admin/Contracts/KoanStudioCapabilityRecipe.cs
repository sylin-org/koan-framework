namespace Koan.Web.Admin.Contracts;

/// <summary>One outcome recipe and how far this host already satisfies it.</summary>
/// <param name="Id">The recipe id (equal to its file name).</param>
/// <param name="Title">The recipe title.</param>
/// <param name="Domain">The recipe domain.</param>
/// <param name="Intent">The id of the intent this recipe belongs to.</param>
/// <param name="Path">The repository-relative recipe path, <c>docs/recipes/&lt;id&gt;.md</c>.</param>
/// <param name="GetsYou">What the recipe delivers.</param>
/// <param name="WorksIf">When the recipe fits.</param>
/// <param name="Costs">What the recipe costs to operate.</param>
/// <param name="Packages">Every package the recipe names, and whether this host composed it.</param>
/// <param name="Status">One of <see cref="KoanStudioCapabilityStatus"/>: active, partial or available.</param>
/// <param name="Install">
/// The catalog install lines for required ingredients this host does not yet satisfy. An ingredient satisfied by any
/// of its alternatives contributes no line, even when its first alternative is not composed.
/// </param>
/// <param name="AgentPrompt">A one-line prompt that asks a coding agent to add this recipe.</param>
public sealed record KoanStudioCapabilityRecipe(
    string Id,
    string Title,
    string Domain,
    string Intent,
    string Path,
    string GetsYou,
    string WorksIf,
    string Costs,
    IReadOnlyList<KoanStudioCapabilityPackage> Packages,
    string Status,
    IReadOnlyList<string> Install,
    string AgentPrompt);
