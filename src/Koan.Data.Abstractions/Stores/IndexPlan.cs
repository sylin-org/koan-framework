using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Abstractions.Stores;

/// <summary>One planned index for a physical storage container.</summary>
public sealed record PlannedIndex(
    IndexName Name,
    IReadOnlyList<FieldName> Members,
    bool Unique,
    bool IsPrimaryKey,
    bool Ttl,
    bool FallbackPlainIndex,
    bool Required,
    IReadOnlyList<FieldName> ScopeLeadingMembers);

/// <summary>One planned full-text / searchable field with its weight and casing rules.</summary>
public sealed record PlannedTextField(
    FieldName Member,
    double Weight,
    bool CaseSensitive,
    string? Language);

/// <summary>The complete framework-issued index and text-search plan for one container variant.</summary>
public sealed record IndexPlan(
    ContainerName Container,
    IReadOnlyList<PlannedIndex> Indexes,
    IReadOnlyList<PlannedTextField> TextFields,
    string TextLanguage);
