using System.ComponentModel.DataAnnotations;
using Koan.Data.Core.Model;

namespace KoanWebApp;

public sealed class Todo : Entity
{
    [Required, MaxLength(140)]
    public string Title { get; set; } = "";

    public bool Done { get; set; }
}
