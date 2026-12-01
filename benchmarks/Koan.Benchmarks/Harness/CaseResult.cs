namespace Koan.Benchmarks.Harness;

/// <summary>A case's outcome. Only <see cref="CaseStatus.Measured"/> carries numbers; the other two carry the reason instead.</summary>
internal enum CaseStatus
{
    /// <summary>The case ran and its statistics are real measurements.</summary>
    Measured,

    /// <summary>Not run, by design (for example a full-mode-only case in smoke mode).</summary>
    NotMeasured,

    /// <summary>Attempted, but it failed or its correctness check refused the result; nothing was recorded as a number.</summary>
    Failed
}

/// <summary>One benchmark case as declared by its scenario.</summary>
internal sealed record BenchmarkCase(string Id, string Title);

/// <summary>The recorded outcome of one case, with the context notes that make the number interpretable.</summary>
internal sealed record CaseResult(
    string Group,
    BenchmarkCase Case,
    CaseStatus Status,
    string? Reason,
    LatencyStats? Stats,
    IReadOnlyList<KeyValuePair<string, string>> Notes)
{
    public string StatusName => Status switch
    {
        CaseStatus.Measured => "measured",
        CaseStatus.NotMeasured => "not-measured",
        _ => "failed"
    };
}
