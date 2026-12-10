namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// The closed set of ways a member's value leaves an Entity (SEC-0045). Every egress asks one question,
/// <see cref="FieldPolicy.MayLeave(Egress)"/>, instead of choosing among sensitivity predicates.
/// </summary>
public enum Egress
{
    /// <summary>REST/JSON responses and caller filter, sort and path admission.</summary>
    Wire = 0,

    /// <summary>MCP tool inputs and results, and AI prompts, understanding and embedding inputs.</summary>
    Agent = 1,

    /// <summary>Vector metadata facets and search text.</summary>
    Index = 2,

    /// <summary>Transport, Events, the outbox, job payloads and step checkpoints.</summary>
    Message = 3,

    /// <summary>Entity cache entries.</summary>
    Cache = 4,
}
