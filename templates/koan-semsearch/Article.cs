using System.ComponentModel.DataAnnotations;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.AI.Attributes;
using Koan.Data.Core.Model;

namespace KoanSemSearchApp;

[Embed("{Title}. {Body}")]
public class Article : Entity
{
    [Required, MaxLength(200), Searchable]
    public string Title { get; set; } = "";

    [Required, Searchable]
    public string Body { get; set; } = "";
}
