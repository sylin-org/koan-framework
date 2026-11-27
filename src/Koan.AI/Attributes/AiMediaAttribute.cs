namespace Koan.AI;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = false)]
public sealed class AiMediaAttribute : Attribute
{
    public string AspectRatio { get; init; } = "1:1";
    public string? Source { get; init; }
    public string? Model { get; init; }
    public string? Voice { get; init; }
}
