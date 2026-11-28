namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// Marks an entity type to emit committed change notifications to registered change sinks.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class StreamChangesAttribute : Attribute, IEntityTraitAttribute
{
    public string? Route { get; init; }

    public EntityTraitKind Traits => EntityTraitKind.StreamsChanges;
}
