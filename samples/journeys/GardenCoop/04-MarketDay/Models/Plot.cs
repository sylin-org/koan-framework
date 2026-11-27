using System.ComponentModel.DataAnnotations;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Koan.Mcp;
using Koan.Web.Authorization;

namespace GardenCoop.Models;

[Access(read: Access.Authenticated, write: "is:steward,is:admin", remove: "is:admin")]
[Mcp("Garden plots managed by co-op members", Name = "plot")]
public sealed class Plot : Entity
{
    [Required]
    public string Name { get; set; } = "";

    [Parent(typeof(Member))]
    public string? MemberId { get; set; }

    public string Notes { get; set; } = "";
}
