namespace Koan.AI;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class AiEvaluatorAttribute : Attribute
{
    public AiEvaluatorAttribute()
    {
    }

    public AiEvaluatorAttribute(double passAbove, double rejectBelow = 0.35)
    {
        PassAbove = passAbove;
        RejectBelow = rejectBelow;
    }

    public double PassAbove { get; init; } = 0.80;
    public double RejectBelow { get; init; } = 0.35;
    public bool EscalateUncertain { get; init; } = true;
    public string? Source { get; init; }
    public string? Model { get; init; }
}
