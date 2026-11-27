using System.ComponentModel.DataAnnotations;
using Koan.Data.Core.Model;
using Koan.Mcp;
using Koan.Web.Authorization;

namespace GardenCoop.Models;

[Access(read: Access.Authenticated, write: "is:steward,is:admin")]
[Mcp("Co-op member directory", Name = "member")]
public class Member : Entity
{
    [Required]
    public string DisplayName { get; set; } = "";

    public string? Phone { get; set; }
}
