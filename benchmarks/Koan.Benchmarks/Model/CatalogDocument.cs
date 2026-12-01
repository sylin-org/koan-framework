using Koan.Benchmarks.Harness;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Benchmarks.Model;

/// <summary>The query-projection catalog item in Koan's own Document layout (identity plus one stored document).</summary>
[Storage(Name = BenchmarkConstants.Query.DocumentTable)]
public class CatalogDocument : Entity
{
    public string Title { get; set; } = "";
    public string Category { get; set; } = "";
    public int Quantity { get; set; }
    public bool Active { get; set; }
    public string Description { get; set; } = "";
}
