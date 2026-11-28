using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Core.Mapping.Runtime;

internal static class MappingLexicalCompiler
{
    /// <summary>The prefix of a lexical index name, as <c>IX_</c> prefixes a declared index.</summary>
    internal const string NamePrefix = "LX_";

    public static MappingLexicalPlan? Compile(MappingPlan plan)
    {
        var spec = LexicalMetadata.Get(plan.EntityType);
        if (spec is null) return null;
        foreach (var property in spec.Properties)
        {
            if (property.IsDefined(typeof(ClassifiedAttribute), inherit: true))
                throw new InvalidOperationException(
                    $"[Searchable] on {plan.EntityType.Name}.{property.Name} is not supported because the property is marked [Classified]. " +
                    "Classified fields are encrypted at rest and cannot be tokenized into a plaintext full-text index; remove [Searchable] from the classified property.");
            if (property.IsDefined(typeof(IgnoreStorageAttribute), inherit: true) ||
                property.IsDefined(typeof(NotMappedAttribute), inherit: true))
                throw new InvalidOperationException(
                    $"[Searchable] on {plan.EntityType.Name}.{property.Name} is not supported because the property is marked [IgnoreStorage] or [NotMapped]. " +
                    "Unpersisted properties cannot participate in a full-text index; remove [Searchable] or persist the property.");
        }
        var bindings = spec.Properties
            .SelectMany(property => plan.Use(MappingPath.Of(property.Name), MappingConsumer.Index).Bindings)
            .ToArray();
        foreach (var binding in bindings)
            if (binding.PhysicalType != typeof(string))
                throw new InvalidOperationException(
                    $"[Searchable] on {plan.EntityType.Name}.{binding.LogicalPath.Leaf} is mapped to a {binding.PhysicalType.Name} value; a full-text index reads text.");
        return new MappingLexicalPlan(NamePrefix + plan.Container.Name, bindings, spec.Language, plan.Id);
    }
}
