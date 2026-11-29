namespace Koan.AI.Connector.Anthropic.Tests.Support;

/// <summary>
/// Sets (or clears) one process environment variable and restores its previous value on dispose. The adapter and
/// its contributor fall back to <c>ANTHROPIC_API_KEY</c>, so activation cells pin it explicitly instead of trusting
/// whatever the machine holds. Safe only because this assembly disables test parallelization.
/// </summary>
internal sealed class EnvironmentVariableScope : IDisposable
{
    private readonly string _name;
    private readonly string? _previous;

    public EnvironmentVariableScope(string name, string? value)
    {
        _name = name;
        _previous = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose() => Environment.SetEnvironmentVariable(_name, _previous);
}
