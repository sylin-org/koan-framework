namespace Koan.Data.Abstractions.Pipeline;

/// <summary>Guarded isolation values take precedence over operation overrides.</summary>
internal static class ManagedFieldValues
{
    internal static IReadOnlyDictionary<string, object?>? Merge(
        IReadOnlyDictionary<string, object?>? values, IReadOnlyDictionary<string, object?>? overrides)
    {
        if (overrides is null || overrides.Count == 0) return values;
        if (values is null || values.Count == 0) return overrides;
        var merged = new Dictionary<string, object?>(values, StringComparer.Ordinal);
        foreach (var kv in overrides) if (!merged.ContainsKey(kv.Key)) merged[kv.Key] = kv.Value;   // isolation wins
        return merged;
    }
}
