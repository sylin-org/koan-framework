using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// Optional per-entity naming override to guide adapters when [Storage] is not set.
/// Explicit [Storage] still wins.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class StorageNamingAttribute : Attribute, IEntityDeclaration
{
    public StorageNamingStyle Style { get; }
    public StorageNamingAttribute(StorageNamingStyle style) => Style = style;
}
