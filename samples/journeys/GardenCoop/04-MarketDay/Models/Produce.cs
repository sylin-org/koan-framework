using Koan.Data.AI.Attributes;
using Koan.Data.Core.Model;
using Koan.Mcp;
using Koan.Web.Authorization;

namespace GardenCoop.Models;

/// <summary>
/// A tenant-scoped produce listing in the co-op. <c>[Embed]</c> indexes its description for semantic search,
/// while <c>[Mcp]</c> projects governed read and semantic-search tools.
/// </summary>
[Access(read: Access.Authenticated)]
[Embed("{Name}. {Description}", Model = "all-MiniLM-L6-v2", Dimensions = 384)]
[Mcp("Seasonal garden harvest catalog", Name = "produce")]
public sealed class Produce : Entity
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
}
