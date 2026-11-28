using System.Text.Json;
using Koan.AI.Contracts.Options;
using Koan.Data.Abstractions;
using Koan.Data.Core;

namespace Koan.AI;

/// <summary>
/// Graph-aware AI context for an entity and its loaded <see cref="Koan.Data.Core.Model.RelationshipGraph{TEntity}"/>
/// (<c>[Parent]</c> references and child collections).
/// </summary>
public readonly struct EntityGraphAiContext<TEntity>
    where TEntity : class, IEntity<string>
{
    private readonly TEntity _entity;

    internal EntityGraphAiContext(TEntity entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        _entity = entity;
    }

    /// <summary>
    /// Loads the entity's direct relationship graph inside the ambient scope, scrubs <c>[Privileged]</c>
    /// and <c>[Classified]</c> (<c>[Pii]</c>, <c>[Phi]</c>, <c>[Pci]</c>, <c>[Secret]</c>) properties
    /// unless opted in via <c>[AllowClassifiedAi]</c> (except write-only/<c>[Secret]</c> which are always scrubbed),
    /// as well as <c>[IgnoreStorage]</c> and <c>[NotMapped]</c> properties across the root entity and all loaded
    /// parents and children, and extracts <typeparamref name="TOut"/>.
    /// </summary>
    public async Task<TOut> Understand<TOut>(
        string? instruction = null,
        ChatOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(_entity);

        var graph = await _entity.Relatives(ct).ConfigureAwait(false);
        var scrubbedGraphJson = JsonSerializer.Serialize(
            new
            {
                entity = graph.Entity,
                parents = graph.Parents,
                children = graph.Children
            },
            EntityUnderstandingExtensions.ScrubbedWireOptions);

        return await Ai.Understand<TOut>(scrubbedGraphJson, instruction, options, ct).ConfigureAwait(false);
    }
}
