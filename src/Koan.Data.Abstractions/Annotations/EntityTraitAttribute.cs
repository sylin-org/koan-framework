namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// Built-in entity-level behavioural traits discovered on <see cref="IEntity"/> declarations.
/// </summary>
[Flags]
public enum EntityTraitKind
{
    None = 0,
    SoftDelete = 1 << 0,
    Audited = 1 << 1,
    StreamsChanges = 1 << 2,

    /// <summary>
    /// <c>[Embedding]</c> or <c>[Embed]</c> (Koan.Data.AI): the Entity's text feeds embeddings, so search falls back to
    /// its text members when it declares no <c>[Searchable]</c>.
    /// </summary>
    Embedded = 1 << 3,
}

/// <summary>
/// Implemented by entity-level trait attributes so metadata compilers can discover entity traits
/// without hard-coding assembly-qualified attribute names.
/// </summary>
public interface IEntityTraitAttribute : IEntityDeclaration
{
    EntityTraitKind Traits { get; }
}
