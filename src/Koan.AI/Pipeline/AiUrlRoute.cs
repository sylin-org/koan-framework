namespace Koan.AI.Pipeline;

/// <summary>
/// AI-0050: the in-process URL pin (<see cref="AiConversationBuilder.WithUrl"/>). Only the builder sets it, through a
/// non-public member of the request, so a request bound from HTTP or MCP has nothing that selects a URL.
/// </summary>
internal sealed record AiUrlRoute(string Url, string Provider);
