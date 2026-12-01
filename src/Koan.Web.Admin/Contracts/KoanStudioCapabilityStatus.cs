namespace Koan.Web.Admin.Contracts;

/// <summary>The status values a <see cref="KoanStudioCapabilityRecipe"/> reports.</summary>
public static class KoanStudioCapabilityStatus
{
    /// <summary>Every required ingredient is satisfied by a composed module.</summary>
    public const string Active = "active";

    /// <summary>Some, but not all, required ingredients are satisfied.</summary>
    public const string Partial = "partial";

    /// <summary>No required ingredient is satisfied yet; the recipe is available to add.</summary>
    public const string Available = "available";
}
