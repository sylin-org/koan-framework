using System;
using Koan.Core.Context;
using Koan.Data.Core;
using Koan.Tenancy.Infrastructure;

namespace Koan.Tenancy;

/// <summary>
/// Carries the ambient <see cref="TenantContext"/> across a durable hop so work runs in the tenant under which it
/// was submitted. The opaque wire form is versioned and restoration requires authenticated ingress provenance.
/// Malformed or unsupported data fails with a safe typed error before any tenant scope is pushed.
///
/// <para>Ordinary capture preserves the explicit tri-state context. When a typed hard-segmentation operation binds
/// the Development fallback, Core asks this carrier to materialize that resolved tenant so a remote receiver cannot
/// silently adopt its own fallback. Host-scoped work with no explicit tenant remains unscoped.</para>
/// </summary>
public sealed class TenantContextCarrier : IKoanContextCarrier
{
    /// <inheritdoc />
    public string AxisKey => Constants.ContextCarriage.AxisKey;

    /// <inheritdoc />
    public ContextIngressTrust MinimumIngressTrust => ContextIngressTrust.Authenticated;

    /// <inheritdoc />
    public IReadOnlyList<string> ScopeDimensions => [Constants.Scope.TenantDimensionId];

    public string? Capture()
    {
        var slice = Tenant.Current;
        if (slice is null) return null;
        return slice.IsHost
            ? Constants.ContextCarriage.HostToken
            : Constants.ContextCarriage.IdPrefix + slice.Id;   // explicit host vs concrete tenant
    }

    /// <inheritdoc />
    public string? CaptureRequired(string dimensionId, string value)
        => string.Equals(dimensionId, Constants.Scope.TenantDimensionId, StringComparison.OrdinalIgnoreCase)
            ? Constants.ContextCarriage.IdPrefix + value
            : Capture();

    /// <inheritdoc />
    public IDisposable Restore(string captured)
        => ReadTenantId(captured) is { } id ? Tenant.Use(id) : Tenant.None();

    /// <summary>
    /// Admits a carried tenant from a peer: the explicit host token, and this host's own Open-posture local tenant, are
    /// admitted; any other tenant id must have a <see cref="TenantRecord"/> on this host, read in host scope. A miss
    /// refuses with <see cref="KoanContextCarrierException.AdmissionRefused"/>, which never names the tenant id.
    /// </summary>
    public async ValueTask Admit(string captured, CancellationToken ct)
    {
        var id = ReadTenantId(captured);
        if (id is null || TenancyAmbient.IsOpenFallback(id)) return;

        TenantRecord? record;
        using (Tenant.None())
            record = await TenantRecord.Get(id, ct).ConfigureAwait(false);

        if (record is null)
            throw KoanContextCarrierException.AdmissionRefused(AxisKey);
    }

    /// <summary>The carried tenant id, or <c>null</c> for the explicit host token; malformed data fails typed.</summary>
    private string? ReadTenantId(string captured)
    {
        if (captured is null)
            throw KoanContextCarrierException.MalformedPayload(AxisKey);

        if (captured == Constants.ContextCarriage.HostToken) return null;
        if (captured.StartsWith(Constants.ContextCarriage.IdPrefix, StringComparison.Ordinal))
        {
            var id = captured[Constants.ContextCarriage.IdPrefix.Length..];
            if (string.IsNullOrWhiteSpace(id))
                throw KoanContextCarrierException.MalformedPayload(AxisKey);
            return id;
        }

        throw captured.StartsWith(Constants.ContextCarriage.VersionPrefix, StringComparison.Ordinal)
            ? KoanContextCarrierException.MalformedPayload(AxisKey)
            : KoanContextCarrierException.UnsupportedVersion(AxisKey);
    }

    /// <inheritdoc />
    public IDisposable Suppress() => KoanContext.Suppress<TenantContext>();
}
