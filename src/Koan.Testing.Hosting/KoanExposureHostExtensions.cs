using Koan.Core.Composition;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Testing.Integration;

/// <summary>
/// ARCH-0155 — what a booted test host exposes, and the checked-in <c>koan.exposure.json</c> a project reviews it by. A spec
/// asserts <see cref="HostExposure.Drift"/> is empty against the file beside the project's <c>koan.lock.json</c>, and calls
/// <see cref="HostExposure.Rewrite"/> once to accept a reviewed change; the framework never boots an application during build.
/// </summary>
public static class KoanExposureHostExtensions
{
    /// <summary>The exposure <paramref name="host"/> resolved at start.</summary>
    public static HostExposure Exposure(this KoanWebTestHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new HostExposure(host.Services.GetRequiredService<KoanExposureRecord>().Entries);
    }
}

/// <summary>One host's resolved exposure, with the file it is reviewed by.</summary>
public sealed class HostExposure(IReadOnlyList<KoanExposure> entries)
{
    /// <summary>Every exposure, ordered by surface, address and action.</summary>
    public IReadOnlyList<KoanExposure> Entries { get; } = entries;

    /// <summary>The <c>koan.exposure.json</c> text this exposure is written as.</summary>
    public string Json => KoanExposureFile.Serialize(Entries);

    /// <summary>What differs from the file at <paramref name="path"/>: <c>+line</c> exposed now, <c>-line</c> reviewed but gone,
    /// <c>key@gate</c> gated differently. Empty when it matches; every entry is new when the file is absent.</summary>
    public IReadOnlyList<string> Drift(string path)
        => KoanExposureFile.Diff(KoanExposureFile.TryRead(path) ?? [], Entries);

    /// <summary>Writes the file at <paramref name="path"/> from this exposure, accepting what it states.</summary>
    public void Rewrite(string path) => File.WriteAllText(path, Json);
}
