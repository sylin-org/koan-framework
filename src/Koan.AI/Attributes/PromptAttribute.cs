namespace Koan.AI;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method | AttributeTargets.Property)]
public sealed class PromptAttribute(string template) : Attribute
{
    public string Template { get; } = template;
}
