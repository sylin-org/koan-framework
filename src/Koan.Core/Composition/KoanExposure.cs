using System.Text.Json.Serialization;

namespace Koan.Core.Composition;

/// <summary>
/// ARCH-0155 — one thing a host lets a caller reach: the <see cref="Surface"/> it is reached through (<c>http</c>, <c>mcp</c>,
/// <c>sse</c>), its <see cref="Address"/> (a method and route template, or a tool name), the <see cref="Entity"/> and
/// <see cref="Action"/> it projects (<c>read</c>, <c>write</c>, <c>remove</c>), and the effective <see cref="Gate"/> in the words the
/// access gate describes itself with, <see cref="OpenGate"/> where nothing judges the caller.
/// </summary>
public sealed record KoanExposure(string Surface, string Address, string? Entity, string Action, string Gate)
{
    /// <summary>The surface of an HTTP route.</summary>
    public const string Http = "http";

    /// <summary>The surface of an MCP tool.</summary>
    public const string Mcp = "mcp";

    /// <summary>The surface of a server-sent change stream.</summary>
    public const string Sse = "sse";

    /// <summary>The gate of an action no caller is judged for.</summary>
    public const string OpenGate = "open";

    /// <summary>The action that removes an Entity's rows.</summary>
    public const string RemoveAction = "remove";

    /// <summary>Whether this is an Entity's removal that any caller, anonymous included, may reach (SEC-0020).</summary>
    [JsonIgnore]
    public bool IsOpenRemove => Entity is not null
        && string.Equals(Action, RemoveAction, StringComparison.Ordinal)
        && string.Equals(Gate, OpenGate, StringComparison.Ordinal);

    /// <summary>The line a review reads: <c>http DELETE /api/orders/{id} -> Order remove: open</c>.</summary>
    [JsonIgnore]
    public string Line => $"{Surface} {Address} -> {(Entity is null ? "" : Entity + " ")}{Action}: {Gate}";
}

/// <summary>
/// ARCH-0155 — what this host exposes, as resolved at start. Holds the section the composition built, so the start check and the
/// test-host helper read what the facts and the resolved lock carry rather than discovering it again.
/// </summary>
public sealed class KoanExposureRecord
{
    private volatile IReadOnlyList<KoanExposure> _entries = [];
    private volatile bool _failed;

    /// <summary>Every exposure of this host, ordered by surface, address and action; empty before start.</summary>
    public IReadOnlyList<KoanExposure> Entries => _entries;

    /// <summary>
    /// Whether the composition tried to resolve the exposure and could not. The exposure is then unknown, which is not the
    /// same as resolved and empty: such a host may expose anything.
    /// </summary>
    public bool Failed => _failed;

    internal void Set(IReadOnlyList<KoanExposure>? entries)
    {
        _entries = entries ?? [];
        _failed = false;
    }

    internal void Fail() => _failed = true;
}
