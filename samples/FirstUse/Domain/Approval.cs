using System.ComponentModel.DataAnnotations;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Mcp;
using Koan.Web.Authorization;

namespace Koan.FirstUse.Domain;

[DataAdapter("sqlite")]
[Mcp("A business request awaiting a decision", Name = "approval")]
[Access(read: Access.Anyone, write: Access.Anyone, remove: "origin:local")]
[StreamChanges]
public sealed class Approval : Entity
{
    [Required, MaxLength(200)]
    public string Subject { get; set; } = "";
    public ApprovalState State { get; set; } = ApprovalState.Pending;
    [Version]
    public long Version { get; set; }
}

public enum ApprovalState { Pending, Approved, Rejected }
