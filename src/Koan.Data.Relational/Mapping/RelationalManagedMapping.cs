using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;

namespace Koan.Data.Relational.Mapping;

/// <summary>Compiles the relational family's managed Id + structured-object convention.</summary>
public static class RelationalManagedMapping
{
    public static MappingPlan Compile<TEntity>(
        string source,
        StorageAddress container,
        string keyName = "Id",
        string objectName = "Json")
        where TEntity : class
    {
        var convention = MappingPlanCompiler.Convention(
            source,
            typeof(TEntity),
            new MappingConvention(container, keyName, objectName));
        var codec = new EntityObjectCodec<TEntity>(convention.Identity.LogicalPath);
        var bindings = convention.Bindings.Select(binding =>
            binding.LogicalPath.IsRoot && binding.Shape == MappingValueShape.Object
                ? new MappingBindingDescriptor(
                    binding.Id,
                    binding.LogicalPath,
                    binding.Role,
                    binding.LogicalType,
                    binding.PhysicalPath,
                    binding.Shape,
                    binding.Direction,
                    binding.Generation,
                    binding.Authority,
                    codec)
                : binding).ToArray();
        return MappingPlanCompiler.Compile(new MappingDescriptor(
            convention.Source,
            convention.EntityType,
            convention.Container,
            convention.Identity,
            bindings));
    }

    private sealed class EntityObjectCodec<TEntity> : IRootObjectMappingCodec
        where TEntity : class
    {
        private readonly MappingPath _identity;
        private readonly RelationalStructuredValueCodec _values = new();
        private readonly JsonSerializerOptions _options = CreateOptions();

        private static JsonSerializerOptions CreateOptions()
        {
            var options = RelationalStructuredValueCodec.ApplyRealConverters(ComparableScalarEncoding.Apply(new JsonSerializerOptions
            {
                PropertyNamingPolicy = null,
                DictionaryKeyPolicy = null,
                PropertyNameCaseInsensitive = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.Never,
                // Hydration is store-authoritative (PMC-061). Replacing collections prevents constructor-seeded
                // entries from surviving hydration and duplicating on save/reload.
                PreferredObjectCreationHandling = JsonObjectCreationHandling.Replace,
                AllowOutOfOrderMetadataProperties = true,
            }));
            options.MakeReadOnly(populateMissingResolver: true);
            return options;
        }

        public EntityObjectCodec(MappingPath identity)
        {
            _identity = identity;
            ExcludedLogicalPaths = new HashSet<MappingPath> { identity };
        }

        public string Id => "koan.relational.entity-object.v1";
        public Type LogicalType => typeof(TEntity);
        public Type PhysicalType => typeof(DataObject);
        public bool CanEncode => true;
        public bool CanDecode => true;
        public IReadOnlySet<MappingPath> ExcludedLogicalPaths { get; }

        public object? Encode(object? logical)
        {
            if (logical is null) return null;
            if (logical is not TEntity entity)
                throw new InvalidCastException($"Managed relational storage expected '{typeof(TEntity).FullName}'.");
            var document = _values.Deserialize(JsonSerializer.Serialize(entity, entity.GetType(), _options)) as DataObject
                ?? throw new InvalidDataException("Managed Entity JSON must be one object.");
            var identityName = _identity.Segments[0];
            return new DataObject(document.Properties.Where(property =>
                !string.Equals(property.Name, identityName, StringComparison.OrdinalIgnoreCase)));
        }

        public object? Decode(object? physical)
        {
            if (physical is null) return null;
            if (physical is not DataObject document)
                throw new InvalidCastException("Managed relational storage expected one structured object.");
            if (EntityDescriptor.TryFor(typeof(TEntity), out var shape) && shape.HasRenamedMembers)
                document = NormalizeRenamedProperties(document, shape);
            return JsonSerializer.Deserialize(_values.Serialize(document), typeof(TEntity), _options)
                ?? throw new InvalidDataException($"Managed Entity JSON could not materialize '{typeof(TEntity).FullName}'.");
        }

        private static DataObject NormalizeRenamedProperties(DataObject document, EntityDescriptor shape)
        {
            var props = document.Properties.ToList();
            var changed = false;
            foreach (var alias in shape.Members)
            {
                if (alias.PriorNames.Count == 0) continue;
                var canonicalIndex = props.FindIndex(p =>
                    string.Equals(p.Name, alias.Name, StringComparison.OrdinalIgnoreCase));
                if (canonicalIndex >= 0 && props[canonicalIndex].Value is not null)
                    continue;

                foreach (var priorName in alias.PriorNames)
                {
                    var priorIndex = props.FindIndex(p =>
                        string.Equals(p.Name, priorName, StringComparison.OrdinalIgnoreCase));
                    if (priorIndex < 0 || priorIndex == canonicalIndex) continue;

                    var priorValue = props[priorIndex].Value;
                    if (priorValue is null && canonicalIndex >= 0) continue;

                    if (canonicalIndex >= 0)
                        props[canonicalIndex] = new DataProperty(alias.Name, priorValue);
                    else
                        props.Add(new DataProperty(alias.Name, priorValue));

                    props.RemoveAt(priorIndex);
                    changed = true;
                    EntityShape.NotifyLegacyAliasRead(typeof(TEntity), alias.Name, priorName);
                    break;
                }
            }
            return changed ? new DataObject(props) : document;
        }
    }
}
