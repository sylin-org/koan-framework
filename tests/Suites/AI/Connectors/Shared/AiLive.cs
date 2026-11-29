namespace Koan.AI.Connectors.Testing;

/// <summary>
/// The double opt-in for live provider cells. A live spec is <c>[Trait("Category","LiveAi")]</c> and its first
/// statement is
/// <c>Assert.SkipUnless(AiLive.IsEnabled &amp;&amp; AiLive.Key("OPENAI_API_KEY") is not null, "why")</c>, so it
/// self-skips in the ratchet even on a machine whose environment holds real keys. Key values are returned for the
/// adapter's options only; never print, log, or assert on them.
/// </summary>
public static class AiLive
{
    /// <summary>The variable that must equal <c>1</c> for any live cell to run.</summary>
    public const string EnabledVariable = "KOAN_AI_LIVE";

    /// <summary>The variable naming a directory where live cells record sanitized fixtures through
    /// <see cref="AiWireRecordingProxy"/>.</summary>
    public const string RecordDirectoryVariable = "KOAN_AI_RECORD_DIR";

    private const string EnabledValue = "1";

    /// <summary>Whether <c>KOAN_AI_LIVE</c> is exactly <c>1</c>.</summary>
    public static bool IsEnabled
        => string.Equals(Environment.GetEnvironmentVariable(EnabledVariable)?.Trim(), EnabledValue, StringComparison.Ordinal);

    /// <summary>The <c>KOAN_AI_RECORD_DIR</c> directory, or null when unset or blank.</summary>
    public static string? RecordDirectory
        => Environment.GetEnvironmentVariable(RecordDirectoryVariable) is { } value && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    /// <summary>The first non-blank value among <paramref name="environmentVariableNames"/>, in order (for example
    /// <c>Key("GLM_API_KEY", "ZHIPU_API_KEY")</c>), or null when none is set.</summary>
    public static string? Key(params string[] environmentVariableNames)
    {
        ArgumentNullException.ThrowIfNull(environmentVariableNames);
        foreach (var name in environmentVariableNames)
        {
            if (Environment.GetEnvironmentVariable(name) is { } value && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    /// <summary>Whether live cells are enabled and one of <paramref name="environmentVariableNames"/> holds a key.</summary>
    public static bool Ready(params string[] environmentVariableNames)
        => IsEnabled && Key(environmentVariableNames) is not null;
}
