using System.IO;
using System.Text.Json;
using Koan.Core.Diagnostics;
using Koan.Core.Infrastructure;

namespace Koan.Core.Composition;

/// <summary>The checked-in <c>koan.exposure.json</c>: the exposure a project has reviewed (ARCH-0155).</summary>
internal sealed record KoanExposureDocument(int Schema, IReadOnlyList<KoanExposure> Exposure)
{
    public const int CurrentSchema = 1;
}

/// <summary>
/// ARCH-0155 — writes, reads and compares <c>koan.exposure.json</c>. The framework never boots an application during build, so the
/// file is written by an explicit step (the test-host helper) and compared at boot, where drift is a fact as the lock's is.
/// </summary>
internal static class KoanExposureFile
{
    public static string Serialize(IReadOnlyList<KoanExposure> exposure)
        => JsonSerializer.Serialize(
            new KoanExposureDocument(KoanExposureDocument.CurrentSchema, Sorted(exposure)),
            KoanLockfileJsonContext.Default.KoanExposureDocument) + "\n";

    public static IReadOnlyList<KoanExposure>? TryRead(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return null;
            return JsonSerializer.Deserialize(File.ReadAllText(path), KoanLockfileJsonContext.Default.KoanExposureDocument)?.Exposure;
        }
        catch
        {
            return null; // A malformed file is "no comparison available", as a malformed lockfile is.
        }
    }

    /// <summary>What differs, as a diff reads: <c>+line</c> exposed now, <c>-line</c> reviewed but gone, <c>key@gate</c> gated differently.</summary>
    public static IReadOnlyList<string> Diff(IReadOnlyList<KoanExposure> locked, IReadOnlyList<KoanExposure> resolved)
    {
        static string Key(KoanExposure e) => $"{e.Surface} {e.Address} {e.Action}";
        var before = locked.GroupBy(Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var after = resolved.GroupBy(Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var keys = new List<string>();
        foreach (var key in after.Keys.Where(k => !before.ContainsKey(k)).Order(StringComparer.Ordinal)) keys.Add("+" + after[key].Line);
        foreach (var key in before.Keys.Where(k => !after.ContainsKey(k)).Order(StringComparer.Ordinal)) keys.Add("-" + before[key].Line);
        foreach (var key in after.Keys.Where(before.ContainsKey).Order(StringComparer.Ordinal))
            if (!string.Equals(before[key].Gate, after[key].Gate, StringComparison.Ordinal)
                || !string.Equals(before[key].Entity, after[key].Entity, StringComparison.Ordinal))
                keys.Add($"{key}@{after[key].Gate}");
        return keys;
    }

    /// <summary>The fact for the comparison of the file at <paramref name="path"/> with <paramref name="resolved"/>, or null where the project keeps none.</summary>
    public static KoanFact? Compare(string? path, IReadOnlyList<KoanExposure> resolved)
    {
        if (path is null || TryRead(path) is not { } locked) return null;
        var drift = Diff(locked, resolved);
        return drift.Count == 0
            ? KoanFact.Create(
                Constants.Diagnostics.Codes.ExposureMatched,
                KoanFactKind.Dependency,
                KoanFactState.Healthy,
                Constants.Composition.ExposureFileName,
                $"{resolved.Count} exposed · {Constants.Composition.ExposureFileName} ok",
                Constants.Diagnostics.Reasons.ExposureMatched,
                null,
                nameof(KoanExposureFile),
                "composition:exposure")
            : KoanFact.Create(
                Constants.Diagnostics.Codes.ExposureDrifted,
                KoanFactKind.Degradation,
                KoanFactState.Degraded,
                Constants.Composition.ExposureFileName,
                $"{Constants.Composition.ExposureFileName} DRIFT({string.Join(", ", drift)})",
                Constants.Diagnostics.Reasons.ExposureDrifted,
                $"Review what the host now exposes, then regenerate {Constants.Composition.ExposureFileName} from the host's resolved exposure.",
                nameof(KoanExposureFile),
                "composition:exposure");
    }

    private static KoanExposure[] Sorted(IReadOnlyList<KoanExposure> exposure)
        => exposure.OrderBy(e => e.Surface, StringComparer.Ordinal)
            .ThenBy(e => e.Address, StringComparer.Ordinal)
            .ThenBy(e => e.Action, StringComparer.Ordinal)
            .ToArray();
}
