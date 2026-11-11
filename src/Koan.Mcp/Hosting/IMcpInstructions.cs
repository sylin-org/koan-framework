namespace Koan.Mcp.Hosting;

/// <summary>
/// AI-0042 — what this application tells an MCP client in <c>initialize</c>'s <c>instructions</c>, composed when a client asks, so
/// it can say what the application is now and where it answers rather than a string fixed in configuration, and the name its
/// <c>serverInfo</c> gives, where the application is named by what it holds rather than by <c>[KoanApp]</c>. Register one as a
/// singleton; with none, <c>Koan:Mcp:Instructions</c> and then the application's description are told, under the application's name.
/// </summary>
/// <example><code>services.AddSingleton&lt;IMcpInstructions, PlaceInstructions&gt;();</code></example>
public interface IMcpInstructions
{
    /// <summary>The instructions, or null to tell none. With a request in hand, it is the client's request to the edge.</summary>
    Task<string?> Instructions(CancellationToken ct);

    /// <summary>The name <c>serverInfo</c> gives, or null for the application's own. With a request in hand, it is the client's
    /// request to the edge.</summary>
    Task<string?> Name(CancellationToken ct) => Task.FromResult<string?>(null);
}
