using System.ComponentModel.DataAnnotations;
using Koan.Data.AI.Attributes;
using Koan.Data.Core.Model;

namespace KoanSemSearchApp;

[Embedding(Template = "{Title}. {Body}")]
public sealed class Article : Entity
{
    [Required, MaxLength(200)]
    public string Title { get; set; } = "";

    [Required]
    public string Body { get; set; } = "";
}
