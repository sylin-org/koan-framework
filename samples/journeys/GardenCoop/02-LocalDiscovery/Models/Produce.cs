using Koan.Data.AI.Attributes;
using Koan.Data.Core.Model;
using Koan.Mcp;

namespace GardenCoop.Models;

/// <summary>
/// A produce listing in the co-op. <c>[Embed]</c> makes a normal <c>Save()</c> index its business description
/// for semantic search, while <c>[Mcp]</c> projects governed read and semantic-search tools.
/// </summary>
[Embed("{Name}. {Description}")]
[Mcp("Seasonal garden harvest catalog", Name = "produce")]
public sealed class Produce : Entity
{
    public string Name { get; set; } = "";
    public string Category { get; set; } = "";
    public string Description { get; set; } = "";
}
