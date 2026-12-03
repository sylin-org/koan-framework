using Koan.Data.Core.Model;

namespace Koan.Data.Core.Relationships
{
    /// <summary>
    /// The relationships of the host's Entities: a type's <c>[Parent]</c> members from its descriptor, and the child edges
    /// the host's <see cref="EntityCatalog"/> inverts from them. A type that is not an Entity has none.
    /// </summary>
    public class RelationshipMetadataService(EntityCatalog catalog) : IRelationshipMetadata
    {
        public IReadOnlyList<(string PropertyName, Type ParentType)> GetParentRelationships(Type entityType)
            => EntityDescriptor.TryFor(entityType, out var descriptor)
                ? descriptor.Parents.Select(static member => (member.Name, member.Parent!)).ToArray()
                : [];

        public IReadOnlyList<Type> GetAllParentTypes(Type entityType)
            => GetParentRelationships(entityType).Select(static x => x.ParentType).Distinct().ToArray();

        public bool HasSingleParent(Type entityType)
        {
            var parentRelationships = GetParentRelationships(entityType);
            return parentRelationships.Count == 1;
        }

        public IReadOnlyList<(string ReferenceProperty, Type ChildType)> GetChildRelationships(Type parentType)
            => catalog.ChildEdges(parentType).Select(static edge => (edge.ReferenceProperty, edge.ChildType)).ToArray();

        public IReadOnlyList<Type> GetAllChildTypes(Type parentType)
            => GetChildRelationships(parentType).Select(static x => x.ChildType).Distinct().ToArray();

        public bool HasSingleChildType(Type entityType)
        {
            var childTypes = GetAllChildTypes(entityType);
            return childTypes.Count == 1;
        }

        public bool HasSingleChildRelationship<TChild>(Type entityType)
        {
            var childRelationships = GetChildRelationships(entityType)
                .Where(x => x.ChildType == typeof(TChild))
                .ToList();
            return childRelationships.Count == 1;
        }

        public void ValidateRelationshipCardinality(Type entityType, string operation)
        {
            switch (operation.ToLowerInvariant())
            {
                case "getparent":
                    if (!HasSingleParent(entityType))
                    {
                        var parentCount = GetParentRelationships(entityType).Count;
                        if (parentCount == 0)
                            throw new InvalidOperationException($"{entityType.Name} has no parent relationships defined");
                        else
                            throw new InvalidOperationException($"{entityType.Name} has multiple parents ({parentCount}). Use GetParents() or GetParent<T>() instead");
                    }
                    break;

                case "getchildren":
                    if (!HasSingleChildType(entityType))
                    {
                        var childTypeCount = GetAllChildTypes(entityType).Count;
                        if (childTypeCount == 0)
                            throw new InvalidOperationException($"{entityType.Name} has no child relationships defined");
                        else
                            throw new InvalidOperationException($"{entityType.Name} has multiple child types ({childTypeCount}). Use GetChildren<T>() or GetChildren<T>(propertyName) instead");
                    }
                    break;

                case "getchildren<t>":
                    // Generic method validation would need runtime type information
                    break;

                default:
                    throw new ArgumentException($"Unknown relationship operation: {operation}");
            }
        }
    }
}
