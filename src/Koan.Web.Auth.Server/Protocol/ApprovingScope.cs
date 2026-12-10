using Koan.Core.Context;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.Auth.Server.Protocol;

/// <summary>
/// SEC-0033 — the ambient scope (tenant, say) a request, a code or a refresh token was approved in. The protocol rows are
/// the host's, so they cannot be partitioned by it; each records the captured ambient bag instead, and a redemption must
/// run in the same one. A code approved under one carrier never mints a grant, remembered consent or refresh family under
/// another. The bag is whatever the host's context carriers capture, so this names no axis and works with none.
/// </summary>
internal static class ApprovingScope
{
    /// <summary>The ambient this request runs in, as a bag to record; null when no carrier contributes one.</summary>
    internal static Dictionary<string, string>? Capture(HttpContext ctx)
        => ctx.RequestServices.GetRequiredService<KoanContextCarrierRegistry>().Capture() is { Count: > 0 } bag
            ? new Dictionary<string, string>(bag, StringComparer.Ordinal)
            : null;

    /// <summary>True when this request runs in exactly the ambient <paramref name="recorded"/> names.</summary>
    internal static bool Matches(HttpContext ctx, IReadOnlyDictionary<string, string>? recorded)
    {
        var current = ctx.RequestServices.GetRequiredService<KoanContextCarrierRegistry>().Capture();
        var currentCount = current?.Count ?? 0;
        var recordedCount = recorded?.Count ?? 0;
        if (currentCount != recordedCount) return false;
        if (currentCount == 0) return true;
        foreach (var pair in recorded!)
            if (!current!.TryGetValue(pair.Key, out var value) || !string.Equals(value, pair.Value, StringComparison.Ordinal))
                return false;
        return true;
    }

    /// <summary>Runs inside the ambient <paramref name="recorded"/> names, for work that belongs to where a row was approved,
    /// whichever request reaches it.</summary>
    internal static IDisposable Enter(HttpContext ctx, IReadOnlyDictionary<string, string>? recorded)
        => ctx.RequestServices.GetRequiredService<KoanContextCarrierRegistry>().Restore(recorded, ContextIngressTrust.HostTrusted);
}
