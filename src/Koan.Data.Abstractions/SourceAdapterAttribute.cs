namespace Koan.Data.Abstractions;

[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class SourceAdapterAttribute : Attribute, Annotations.IEntityDeclaration
{
    public string Provider { get; }
    public SourceAdapterAttribute(string provider) => Provider = provider;
}
