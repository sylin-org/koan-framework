namespace Koan.AI.Contracts.Adapters;

public sealed record EvaluateRequest
{
    public required string Candidate { get; init; }
    public string? Reference { get; init; }
    public string? Instruction { get; init; }
    public string? Model { get; init; }
}

public sealed record EvaluateResponse
{
    public required double Score { get; init; }
    public string? Reason { get; init; }
    public string? Model { get; init; }
}

public interface IEvaluatorAdapter : IAiAdapter
{
    Task<EvaluateResponse> Evaluate(EvaluateRequest request, CancellationToken ct = default);
}
