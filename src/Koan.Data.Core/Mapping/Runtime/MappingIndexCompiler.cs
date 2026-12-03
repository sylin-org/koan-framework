using Koan.Data.Abstractions;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Mapping.Runtime;

/// <summary>
/// A mapping plan's indexes: the primary key over the plan's identity, then the Entity descriptor's declared indexes
/// (member and type <c>[Index]</c>/<c>[Unique]</c>, and the <c>[Ttl]</c> member's), each resolved through the plan to
/// its mapped bindings, so a member stored at a nested path is indexed there.
/// </summary>
internal static class MappingIndexCompiler
{
    public static MappingIndexPlan[] Compile(MappingPlan plan)
    {
        var indexes = new List<MappingIndexPlan>
        {
            new(
                $"PK_{plan.Container.Name}",
                plan.Identity.Parts.Select(part => plan.Bindings.Single(binding => binding.Id == part.Id)),
                unique: true,
                primary: true,
                ttl: false,
                plan.Id)
        };

        foreach (var index in EntityDescriptor.For(plan.EntityType).Indexes)
        {
            if (index.IsPrimaryKey) continue;
            var paths = index.Properties.Select(static property => MappingPath.Of(property.Name)).ToArray();
            if (paths.Length == 1 && paths[0].Equals(plan.Identity.LogicalPath)) continue;
            indexes.Add(Build(
                plan,
                index.Name ?? $"IX_{plan.Container.Name}_{string.Join('_', paths.Select(static path => path.Leaf))}",
                paths,
                index.Unique,
                index.Ttl,
                index.Required,
                nameDeclared: index.Name is not null,
                fallbackPlainIndex: index.FallbackPlainIndex));
        }

        return indexes.ToArray();
    }

    private static MappingIndexPlan Build(
        MappingPlan plan,
        string name,
        IEnumerable<MappingPath> paths,
        bool unique,
        bool ttl,
        bool required = false,
        bool nameDeclared = false,
        bool fallbackPlainIndex = false)
    {
        var bindings = paths.SelectMany(path => plan.Use(path, MappingConsumer.Index).Bindings).ToArray();
        if (ttl && (bindings.Length != 1 || !IsTemporal(bindings[0].LogicalType)))
            throw new InvalidOperationException($"TTL index '{name}' requires one mapped temporal scalar.");
        return new MappingIndexPlan(name, bindings, unique, primary: false, ttl, plan.Id, required, nameDeclared)
        {
            FallbackPlainIndex = fallbackPlainIndex
        };
    }

    private static bool IsTemporal(Type type)
    {
        var effective = Nullable.GetUnderlyingType(type) ?? type;
        return effective == typeof(DateTime) || effective == typeof(DateTimeOffset);
    }
}
