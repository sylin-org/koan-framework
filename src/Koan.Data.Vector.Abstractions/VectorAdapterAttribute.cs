using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Vector.Abstractions;

[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class VectorAdapterAttribute : Attribute, IVectorAdapterAttribute
{
    public string Provider { get; }
    public VectorAdapterAttribute(string provider) => Provider = provider;
}