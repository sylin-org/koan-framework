namespace Koan.AI.Web.Tests.Support;

/// <summary>Where a stub source is and the model it names for each capability: its route is
/// <c>http://{source}.koan.test</c> and its default model for a capability is <c>{source}-{capability}</c>.</summary>
internal static class AiWebTestSources
{
    public const string Chat = "Chat";
    public const string Embedding = "Embedding";
    public const string Imagine = "Imagine";

    public static string MemberUrl(string source) => $"http://{source}.koan.test";

    public static string ModelFor(string source, string capability) => $"{source}-{capability.ToLowerInvariant()}";
}
