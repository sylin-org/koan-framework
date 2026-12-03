namespace Koan.Data.Abstractions;

[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class DataAdapterAttribute : Attribute, Annotations.IEntityDeclaration
{
    public string Provider { get; }
    public DataAdapterAttribute(string provider) => Provider = provider;
}
