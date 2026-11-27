using Koan.Data.Abstractions.Annotations;
using Koan.Data.AI.Attributes;
using Koan.Data.Core.Model;
using Koan.Mcp;
using Koan.Web.Authorization;

namespace GardenCoop.Models;

/// <summary>
/// A tenant-scoped produce listing in the co-op. <c>[Embed]</c> indexes its description for semantic discovery,
/// <c>[Lexical]</c> maintains an FTS5 keyword index, and <c>[Mcp]</c> projects governed tools.
/// </summary>
[Access(read: Access.Authenticated)]
[Embed("{Name}. {Description}")]
[Mcp("Seasonal garden harvest catalog", Name = "produce")]
public class Produce : Entity
{
    [Lexical]
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    [Lexical]
    public string Description { get; set; } = "";
}
