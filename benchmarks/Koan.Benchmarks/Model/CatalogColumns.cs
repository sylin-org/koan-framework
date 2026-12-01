using System.ComponentModel.DataAnnotations.Schema;
using Koan.Benchmarks.Harness;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Benchmarks.Model;

/// <summary>
/// The same catalog item bound column by column to a table Koan did not create (DATA-0183 Columns layout). The
/// scenario creates and seeds the table with raw SQL before the host starts, as a brownfield database would be.
/// </summary>
[Storage(Name = BenchmarkConstants.Query.ColumnsTable, Layout = StorageLayout.Columns)]
public class CatalogColumns : Entity
{
    [Column("title")]
    public string Title { get; set; } = "";

    [Column("category")]
    public string Category { get; set; } = "";

    [Column("quantity")]
    public int Quantity { get; set; }

    [Column("active")]
    public bool Active { get; set; }

    [Column("description")]
    public string Description { get; set; } = "";
}
