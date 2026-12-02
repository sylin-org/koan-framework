using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;

namespace AotRelational;

/// <summary>A Restrict child: its project cannot be removed while the task exists.</summary>
[Storage(Name = "aot_tasks", Layout = StorageLayout.Document)]
public sealed class AotTask : Entity<Guid>
{
    [Parent<AotProject>(OnDelete = DeleteBehavior.Restrict)]
    public Guid ProjectId { get; set; }

    public string Title { get; set; } = string.Empty;
}
