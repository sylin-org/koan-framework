using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Core;

/// <summary>
/// The column-name rule (DATA-0105 phase 3a): <c>[Column]</c> wins over a property's <c>[StorageName]</c>, else the CLR
/// name. The rule is <see cref="DeclaredColumnName"/>; an Entity member's <see cref="Model.EntityMember.ColumnName"/>
/// applies it to the member's declarations, and a reader holding a member reads that. The helpers below apply it to a
/// bare property a store reaches outside the member table (a nested mapping path), and to the relational and vector
/// readers that still re-read root properties (R45, R48). Classification reads the member's name for AES-GCM associated
/// data, so the rule's result must never change. The projected-member set is the descriptor's <see cref="Model.EntityDescriptor.Projection"/>.
/// </summary>
public static class ProjectionResolver
{
    /// <summary>The column a declaration list names: <c>[Column]</c> ?? <c>[StorageName]</c>; null when it names none.</summary>
    public static string? DeclaredColumnName(IEnumerable<Attribute> declarations)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        string? storageName = null;
        foreach (var declaration in declarations)
        {
            switch (declaration)
            {
                case ColumnAttribute { Name: { } column } when !string.IsNullOrWhiteSpace(column):
                    return column;
                case StorageNameAttribute { Name: { } named } when storageName is null && !string.IsNullOrWhiteSpace(named):
                    storageName = named;
                    break;
            }
        }

        return storageName;
    }

    /// <summary>The storage column name for a property: <c>[Column]</c> ?? property <c>[StorageName]</c> ?? the CLR name.</summary>
    public static string ColumnNameOf(PropertyInfo p)
    {
        ArgumentNullException.ThrowIfNull(p);
        return DeclaredColumnName(Attribute.GetCustomAttributes(p, inherit: true)) ?? p.Name;
    }

    /// <summary>
    /// The column name a property declares, without the CLR-name fallback of <see cref="ColumnNameOf"/>:
    /// <c>[Column]</c> ?? property <c>[StorageName]</c>. False when the property declares neither (DATA-0183).
    /// </summary>
    /// <param name="p">The property.</param>
    /// <param name="name">The declared column name when the method returns true; otherwise null.</param>
    public static bool TryExplicitColumnName(PropertyInfo p, [NotNullWhen(true)] out string? name)
    {
        ArgumentNullException.ThrowIfNull(p);
        name = DeclaredColumnName(Attribute.GetCustomAttributes(p, inherit: true));
        return name is not null;
    }

    /// <summary>True when a property is excluded from storage projection: <c>[NotMapped]</c> or <c>[IgnoreStorage]</c>.</summary>
    public static bool IsExcludedFromStorage(PropertyInfo p)
        => p.GetCustomAttribute<NotMappedAttribute>(inherit: true) is not null
        || p.GetCustomAttribute<IgnoreStorageAttribute>(inherit: true) is not null;
}
