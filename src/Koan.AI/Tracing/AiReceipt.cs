namespace Koan.AI;

public sealed record AiStepReceipt(
    string Name,
    string Kind,
    string? Provider,
    string? Model,
    int? TokensIn,
    int? TokensOut,
    TimeSpan Latency,
    string? Note = null,
    string? Failure = null,
    bool UsageReported = true);

public sealed record AiReceipt(
    string? Provider,
    string? Model,
    int TokensIn,
    int TokensOut,
    TimeSpan Latency,
    IReadOnlyList<AiStepReceipt> Steps);

public sealed record AiTraced<T>(T Value, AiReceipt Receipt);

public sealed record AiTraceEvent(
    string Type,
    AiStepReceipt? Step = null,
    object? Result = null,
    AiReceipt? Receipt = null,
    string? Error = null,
    DateTimeOffset TimestampUtc = default)
{
    public DateTimeOffset TimestampUtc { get; init; } = TimestampUtc == default ? DateTimeOffset.UtcNow : TimestampUtc;
}
