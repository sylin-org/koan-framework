namespace Koan.AI;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
public sealed class UnderstandAttribute<T> : Attribute
{
    public string? Prompt { get; init; }
    public bool Async { get; init; } = true;
    public string? Source { get; init; }
    public string? Model { get; init; }
}
