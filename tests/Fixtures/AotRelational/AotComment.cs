using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;

namespace AotRelational;

/// <summary>A Cascade child: removing its project removes it.</summary>
[Storage(Name = "aot_comments", Layout = StorageLayout.Document)]
public sealed class AotComment : Entity<Guid>
{
    [Parent<AotProject>(OnDelete = DeleteBehavior.Cascade)]
    public Guid ProjectId { get; set; }

    public string Body { get; set; } = string.Empty;
}
