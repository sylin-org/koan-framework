namespace Koan.AI.Connectors.Testing.OpenAiWire;

/// <summary>
/// Sets process environment variables for one spec and restores their previous values on dispose, so a machine whose
/// environment holds real keys cannot leak them into a hermetic cell (the assembly runs specs serially).
/// </summary>
public sealed class EnvironmentScope : IDisposable
{
    /// <summary>Every key variable a connector in this package falls back to.</summary>
    public static readonly string[] ProviderKeyVariables = ["OPENAI_API_KEY", "GLM_API_KEY", "ZHIPU_API_KEY"];

    /// <summary>
    /// Configuration prefixes an AddKoan() host reads from the process environment (both the <c>__</c> and the
    /// <c>:</c> spelling); a developer's <c>Koan__Ai__Glm__BaseUrl</c>, <c>Koan__Providers__Ai</c> or <c>ConnectionStrings__LMStudio</c> must not
    /// redirect or reconfigure a hermetic host.
    /// </summary>
    public static readonly string[] HostConfigurationPrefixes = ["Koan__Ai__", "Koan__Providers__", "Koan:Ai:", "Koan:Providers:", "ConnectionStrings__", "ConnectionStrings:"];

    private readonly Dictionary<string, string?> _previous = new(StringComparer.Ordinal);

    private EnvironmentScope()
    {
    }

    /// <summary>
    /// Clears every provider key variable and every Koan AI / provider-switchboard configuration variable for the
    /// scope's lifetime.
    /// </summary>
    public static EnvironmentScope WithoutProviderKeys()
    {
        var names = new List<string>(ProviderKeyVariables);
        foreach (string name in Environment.GetEnvironmentVariables().Keys)
        {
            if (HostConfigurationPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                names.Add(name);
            }
        }

        return Set(names.Select(static name => (name, (string?)null)));
    }

    /// <summary>Sets each variable (null clears it) for the scope's lifetime.</summary>
    public static EnvironmentScope Set(IEnumerable<(string Name, string? Value)> values)
    {
        var scope = new EnvironmentScope();
        foreach (var (name, value) in values)
        {
            if (!scope._previous.ContainsKey(name))
            {
                scope._previous[name] = Environment.GetEnvironmentVariable(name);
            }

            Environment.SetEnvironmentVariable(name, value);
        }

        return scope;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var (name, value) in _previous)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        _previous.Clear();
    }
}
