using System;
using System.Threading;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>The ambient conformance tenant, and whether <see cref="ConformanceMember"/> is tenant-scoped.</summary>
public static class ConformanceTenancy
{
    public const string DimensionId = "tenant";

    private static readonly AsyncLocal<string?> Tenant = new();

    private static readonly AsyncLocal<bool> _segmented = new();

    /// <summary>
    /// Whether a host composed now has the tenant dimension. Off, the host plans <see cref="ConformanceMember"/>'s
    /// unique index as every Koan before DATA-0150 planned it: global. A spec sets it before it boots a host.
    /// </summary>
    public static bool Segmented { get => _segmented.Value; set => _segmented.Value = value; }

    public static string? Current => Tenant.Value;

    public static IDisposable Use(string tenant)
    {
        var previous = Tenant.Value;
        Tenant.Value = tenant;
        return new Scope(previous);
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => Tenant.Value = previous;
    }
}

/// <summary>The DATA-0150 entity: one unique member, as an application would declare it.</summary>
public sealed class ConformanceMember : Entity
{
    [Index(Unique = true)]
    public string Email { get; set; } = "";
}

/// <summary>The DATA-0150 entity whose unique index the application names, as <c>[Index(Name = ...)]</c> declares it.</summary>
[Storage(Name = "KOAN_CONFORMANCE_NAMED_MEMBER")]
public sealed class ConformanceNamedMember : Entity
{
    [Index(Name = "ux_conformance_named_code", Unique = true)]
    public string Code { get; set; } = "";
}
