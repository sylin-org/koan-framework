namespace Koan.Core.Scope;

/// <summary>A required scope dimension could not be bound before physical work began.</summary>
public sealed class ScopeRequiredException : InvalidOperationException
{
    public ScopeRequiredException(string dimensionId, string operation, string correction)
        : base($"Scope dimension '{dimensionId}' is required for '{operation}'. {correction}")
    {
        DimensionId = dimensionId;
        Operation = operation;
        Correction = correction;
    }

    public string DimensionId { get; }

    public string Operation { get; }

    public string Correction { get; }
}
