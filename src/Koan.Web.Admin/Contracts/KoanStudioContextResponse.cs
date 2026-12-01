using Koan.Core;

namespace Koan.Web.Admin.Contracts;

public sealed record KoanStudioContextResponse(
    DateTimeOffset CapturedAtUtc,
    KoanEnvironmentSnapshot Environment,
    KoanStudioEndpoints Endpoints,
    IReadOnlyList<KoanStudioEntityDescriptor> Entities);

public sealed record KoanStudioEndpoints(
    string StudioUrl,
    string AdminUiUrl,
    string AdminStatusUrl,
    string AdminHealthUrl,
    string FactsUrl,
    string ClientMjsUrl,
    string ClientDtsUrl,
    string OpenApiUrl,
    string SwaggerUrl,
    string McpMapUrl)
{
    /// <summary>The Development-only schema investigation route; append <c>?entity=</c> and an Entity name (DATA-0183).</summary>
    public string? SchemaUrl { get; init; }

    /// <summary>The Development-only "Capabilities &amp; Needs" route: composed modules and the outcome catalog.</summary>
    public string? CapabilitiesUrl { get; init; }
}

public sealed record KoanStudioEntityDescriptor(
    string EntityName,
    string FullName,
    string KeyType,
    string IdPropertyName,
    bool IsAudited,
    bool IsSoftDelete,
    int TotalFieldCount,
    IReadOnlyList<KoanStudioParentEdge> ParentRelationships,
    bool HasRenamedMembers,
    IReadOnlyList<KoanStudioRenamedAlias> RenamedAliases,
    IReadOnlyList<KoanStudioFieldPolicy> SensitiveFields,
    IReadOnlyList<KoanStudioStateMachine> StateMachines);

public sealed record KoanStudioParentEdge(
    string PropertyName,
    string ParentType,
    string ParentFullName,
    string OnDelete);

public sealed record KoanStudioRenamedAlias(
    string PropertyName,
    IReadOnlyList<string> PriorNames);

public sealed record KoanStudioFieldPolicy(
    string Name,
    string PropertyType,
    bool IsPrivileged,
    string WirePolicy,
    bool EncryptAtRest,
    string? Category);

public sealed record KoanStudioStateMachine(
    string StatePropertyName,
    string StateType,
    IReadOnlyList<string> InitialStates,
    IReadOnlyList<KoanStudioStateTransition> Transitions);

public sealed record KoanStudioStateTransition(
    string Verb,
    IReadOnlyList<string> From,
    string To,
    string? Access,
    bool HasGuard);
