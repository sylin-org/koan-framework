using Koan.Data.Core.Model;

namespace RecipeApi;

public sealed class Recipe : Entity
{
    public string Title { get; set; } = "";
    public string[] Ingredients { get; set; } = [];
    public string Instructions { get; set; } = "";
}
