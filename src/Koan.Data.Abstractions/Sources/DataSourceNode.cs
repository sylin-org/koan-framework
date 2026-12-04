using Koan.Core.Failures;
using Koan.Core.Nodes;

namespace Koan.Data.Abstractions.Sources;

/// <summary>What a read-only <c>Validate</c> step observed for a Data source, binding, or storage variant.</summary>
public enum DataTargetValidationKind
{
    /// <summary>The target already exists and serves cleanly; provisioning is skipped.</summary>
    Present,

    /// <summary>The target is absent and needs provisioning if source policy and <see cref="ProvisioningGate"/> allow it.</summary>
    Missing,

    /// <summary>The target serves with a limitation.</summary>
    Degraded,

    /// <summary>The target cannot serve in its current state.</summary>
    Invalid
}

/// <summary>
/// Read-only result returned by a Data <c>Validate</c> initialization step before <c>Provision</c> runs (ARCH-0151 §8, D9).
/// </summary>
public sealed record DataTargetValidation
{
    private DataTargetValidation() { }

    /// <summary>What <c>Validate</c> observed.</summary>
    public DataTargetValidationKind Kind { get; private init; }

    /// <summary>Why a degraded or invalid target cannot serve fully; null otherwise.</summary>
    public AdapterReason? Reason { get; private init; }

    /// <summary>Human-readable summary of what was observed.</summary>
    public string Message { get; private init; } = string.Empty;

    /// <summary>Corrective action when missing, degraded, or invalid.</summary>
    public string? Correction { get; private init; }

    /// <summary>True when retries cannot fix the failure without a configuration change.</summary>
    public bool UntilChanged { get; private init; }

    /// <summary>Optional exception factory thrown to surface the failure in the step's own exception type on <see cref="AdapterNode.Ready"/>.</summary>
    public Func<Exception>? Error { get; private init; }

    /// <summary>The target is present and needs no provisioning.</summary>
    public static DataTargetValidation Present { get; } = new() { Kind = DataTargetValidationKind.Present };

    /// <summary>The target is missing and requires provisioning if permitted.</summary>
    public static DataTargetValidation Missing(
        string message,
        string? correction = null,
        Func<Exception>? whenUncreatable = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new()
        {
            Kind = DataTargetValidationKind.Missing,
            Message = message,
            Correction = correction,
            Error = whenUncreatable
        };
    }

    /// <summary>The target exists and serves with a degraded limitation.</summary>
    public static DataTargetValidation Degraded(AdapterReason reason, string message, string correction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(correction);
        return new()
        {
            Kind = DataTargetValidationKind.Degraded,
            Reason = reason,
            Message = message,
            Correction = correction
        };
    }

    /// <summary>The target cannot serve.</summary>
    public static DataTargetValidation Invalid(
        AdapterReason reason,
        string message,
        string correction,
        bool untilChanged = false,
        Func<Exception>? error = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(correction);
        return new()
        {
            Kind = DataTargetValidationKind.Invalid,
            Reason = reason,
            Message = message,
            Correction = correction,
            UntilChanged = untilChanged,
            Error = error
        };
    }
}

/// <summary>The validate, provision, and verify steps a Data store or adapter contributes for a node (data §8).</summary>
public sealed record DataLifecycleSteps(
    Func<AdapterNode, CancellationToken, ValueTask<DataTargetValidation>>? Validate = null,
    Func<AdapterNode, CancellationToken, ValueTask<StepVerdict>>? Provision = null,
    Func<AdapterNode, CancellationToken, ValueTask<StepVerdict>>? Verify = null);

/// <summary>How a Data adapter factory declares one source node in the host's <see cref="AdapterGraph"/> (D9).</summary>
public sealed record DataSourceNodeDescriptor
{
    /// <summary>Single configured route for the node's probe, or null when the adapter has nothing to reach.</summary>
    public string? Route { get; init; }

    /// <summary>Ordered routes for a multi-endpoint source; mutually exclusive with <see cref="Route"/>.</summary>
    public IReadOnlyList<string> Routes { get; init; } = [];

    /// <summary>Discovery service name used when <see cref="Route"/> is <c>auto</c>.</summary>
    public string? DiscoveryService { get; init; }

    /// <summary>Owner object implementing <see cref="Koan.Core.Routes.IAdapterProbe"/> when the source is reachable.</summary>
    public object? Owner { get; init; }

    /// <summary>Node profile (timeouts, credentials, HTTP settings, name grammar).</summary>
    public AdapterProfile? Profile { get; init; }

    /// <summary>Cross-node dependencies needed by this source node.</summary>
    public IReadOnlyList<NodeDependency> Dependencies { get; init; } = [];

    /// <summary>Data §8 Validate/Provision/Verify steps for the source node itself.</summary>
    public DataLifecycleSteps? Lifecycle { get; init; }

    /// <summary>Source-level consent for automatic provisioning in Production.</summary>
    public bool ProvisionConsent { get; init; }
}

/// <summary>
/// Optional contract implemented by a Data factory to declare its source node's route, probe, profile, dependencies,
/// and source-level lifecycle steps (D9).
/// </summary>
public interface IDataSourceNodeFactory
{
    /// <summary>Describes the source node for <paramref name="plan"/> without performing I/O.</summary>
    DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan);
}
