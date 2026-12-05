using System.Collections.Generic;
using System.Linq;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Core.Hosting.App;

namespace Koan.Data.Core.Axes;

/// <summary>
/// The boot-report self-projection of the active data-axis planes (ARCH-0101 §9) — the same self-reporting machinery
/// as the boot report, listing what data-segmentation is composed app-wide. The explicit overload reads exactly one
/// host; the parameterless facade reads the active composition/host. Per-entity detail (the active fold + adapter
/// satisfaction) lives in <see cref="DataAxis.Explain"/>.
/// </summary>
public static class DataAxisReport
{
    /// <summary>Summarizes the registry owned by an explicit host.</summary>
    public static string? Summarize(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        using var host = AppHost.PushScope(services);
        return Summarize();
    }

    /// <summary>A one-line summary of the registered axis planes, or <c>null</c> when none is registered (the boot
    /// report omits the line entirely — off = structurally absent).</summary>
    public static string? Summarize()
    {
        var fields = ManagedFieldRegistry.All;
        var hasOverrides = !OperationOverrideRegistry.IsEmpty;
        var hasParticles = !StorageNameParticleRegistry.IsEmpty;
        if (fields.Count == 0 && !hasOverrides && !hasParticles) return null;

        var parts = new List<string>();
        if (fields.Count > 0)
            parts.Add("fields=[" + string.Join(", ", fields.Select(f =>
                $"{f.StorageName}:{(DataCapabilityIds.FormatIsolation(f.RequiredIsolation) is { } c ? c : "none")}")) + "]");
        if (hasOverrides) parts.Add("operation-overrides=on");
        if (hasParticles) parts.Add("container-particles=on");
        return string.Join("; ", parts);
    }
}
