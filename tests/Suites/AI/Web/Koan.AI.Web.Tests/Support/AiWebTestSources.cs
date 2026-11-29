using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;

namespace Koan.AI.Web.Tests.Support;

/// <summary>Source definitions in the shape provider activators publish: one member, source-level capabilities keyed
/// the way the router reads them (<c>Chat</c>, <c>Embedding</c>, ...), each bound to <c>{source}-{capability}</c>.</summary>
internal static class AiWebTestSources
{
    public const string Chat = "Chat";
    public const string Embedding = "Embedding";
    public const string Imagine = "Imagine";

    public static string MemberUrl(string source) => $"http://{source}.koan.test";

    public static string ModelFor(string source, string capability) => $"{source}-{capability.ToLowerInvariant()}";

    public static AiSourceDefinition Create(string source, string provider, int priority, params string[] capabilities) => new()
    {
        Name = source,
        Provider = provider,
        Priority = priority,
        Origin = "explicit-config",
        Capabilities = capabilities.ToDictionary(
            capability => capability,
            capability => new AiCapabilityConfig { Model = ModelFor(source, capability) },
            StringComparer.OrdinalIgnoreCase),
        Members = [new AiMemberDefinition { Name = $"{source}::primary", ConnectionString = MemberUrl(source), Order = 0 }]
    };
}
