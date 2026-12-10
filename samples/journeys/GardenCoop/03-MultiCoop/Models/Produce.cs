using Koan.Data.Abstractions.Annotations;
using Koan.Data.AI.Attributes;
using Koan.Data.Core.Model;
using Koan.Mcp;
using Koan.Web.Authorization;

namespace GardenCoop.Models;

/// <summary>
/// A tenant-scoped produce listing in the co-op. <c>[Embed]</c> indexes its description for semantic discovery,
/// <c>[Searchable]</c> maintains an FTS5 keyword index, and <c>[Mcp]</c> projects governed tools.
/// </summary>
[Access(read: Access.Authenticated, write: "is:steward,is:admin", remove: "is:admin")]
[Embed("{Name}. {Description}")]
[Mcp("Seasonal garden harvest catalog", Name = "produce")]
public class Produce : Entity
{
    [Searchable]
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    [Searchable]
    public string Description { get; set; } = "";
}
