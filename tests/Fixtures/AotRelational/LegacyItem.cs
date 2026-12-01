using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace AotRelational;

/// <summary>A Columns-layout entity bound to an existing raw SQLite table (DATA-0183).</summary>
[Storage(Name = "aot_legacy_items", Layout = StorageLayout.Columns)]
public sealed class LegacyItem : Entity<long>
{
    public string Label { get; set; } = string.Empty;
    public LegacyTier Tier { get; set; }
    [Column("created_utc")]
    public DateTime CreatedUtc { get; set; }
}
