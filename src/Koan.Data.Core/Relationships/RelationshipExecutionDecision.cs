namespace Koan.Data.Core.Relationships;

/// <summary>
/// Safe, inspectable outcome of one relationship read. Where the filter and the take were judged is the read plan's own
/// fact for the child Entity; the decision names only what the caller asked and what came back.
/// </summary>
public sealed record RelationshipExecutionDecision(
    string Provider,
    int ParentCount,
    int ResultCount,
    int? CandidateLimit);
