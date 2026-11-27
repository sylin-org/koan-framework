using System.ComponentModel.DataAnnotations;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Web.Authorization;

namespace GardenCoop.Models;

[Access(read: Access.Authenticated, write: "is:steward,is:admin")]
public sealed class Member : Entity
{
    [Required]
    public string DisplayName { get; set; } = "";

    [Pii]
    public string? Phone { get; set; }
}
