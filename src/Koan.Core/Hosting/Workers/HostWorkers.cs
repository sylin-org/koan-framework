using Koan.Core.Diagnostics;
using Microsoft.Extensions.Options;

namespace Koan.Core.Hosting.Workers;

/// <summary>
/// The host's worker plan: whether its periodic workers run and which ones it declared. It is fixed when the host is
/// built, so the facts read it correctly before any worker starts.
/// </summary>
internal sealed class HostWorkers : IKoanFactSource
{
    internal const string FactCode = "koan.hosting.workers";

    public HostWorkers(IOptions<KoanWorkersOptions> options, IEnumerable<KoanWorkerDeclaration> declarations)
    {
        Enabled = options.Value.Enabled;
        Workers = declarations.Select(d => d.Name).Distinct(StringComparer.Ordinal).OrderBy(n => n, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Whether the host runs its periodic workers.</summary>
    public bool Enabled { get; }

    /// <summary>The periodic workers the host declared.</summary>
    public IReadOnlyList<string> Workers { get; }

    public long Version => 0;

    public IEnumerable<KoanFactDescriptor> Facts()
    {
        var names = Workers.Count == 0 ? "none declared" : string.Join(", ", Workers);
        yield return new KoanFactDescriptor(
            Code: FactCode,
            Kind: KoanFactKind.Capability,
            State: KoanFactState.Observed,
            Subject: "workers",
            Summary: Enabled
                ? $"on ({KoanWorkersOptions.EnabledKey}): {names}"
                : $"off ({KoanWorkersOptions.EnabledKey}=false); held: {names}",
            ReasonCode: Enabled ? "workers-on" : "workers-off",
            Correction: Enabled ? null : $"Set {KoanWorkersOptions.EnabledKey}=true to run the held workers.",
            Source: "Koan.Core",
            CorrelationId: "host");
    }
}
