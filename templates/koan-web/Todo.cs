using System.ComponentModel.DataAnnotations;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace KoanWebApp;

[Searchable]
public class Todo : Entity
{
    [Required, MaxLength(140)]
    public string Title { get; set; } = "";

    public bool Done { get; set; }
}
