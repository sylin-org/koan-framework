using System;
using Koan.Core.Diagnostics;
using Koan.Core.Infrastructure;

namespace Koan.Core.Hosting.Bootstrap;

/// <summary>
/// The single fail-loud signal for boot-time module failures (Track F · fail-fast.json).
/// Thrown by <see cref="AppBootstrapper.InitializeModules"/> when module registration fails, or when
/// a host composed after the manifest-invoker itself failed starts (<see cref="KoanBootGate"/>). Only the
/// manifest-invoker failure honors the host configuration key <c>Koan:Boot:Lenient</c> (alias <c>KOAN_BOOT_LENIENT</c>);
/// a compiled constitution always fails closed.
/// </summary>
/// <remarks>
/// <para>
/// No <c>ILogger</c> exists at <c>InitializeModules</c> time (it runs on <c>IServiceCollection</c>
/// before the provider/configuration are built), so the exception itself is the diagnostic channel
/// and MUST name the failing module. This mirrors the framework's existing boot-time fail-fast
/// canon in <c>KoanBackgroundServiceOrchestrator.FailFastOnStartupFailure</c> and .NET 6's
/// <c>BackgroundService</c> StopHost migration. Per fail-fast.json this is the ONLY new exception
/// type — no <c>KoanException</c> hierarchy / <c>KoanDataException</c> provider-wrapping is added.
/// </para>
/// </remarks>
public sealed class KoanBootException : Exception
{
    /// <summary>The phase prefix of a registry manifest-loader failure, the one failure a lenient boot admits.</summary>
    public const string ManifestInvokerPhase = "manifest-invoker";

    /// <summary>Creates the exception naming the failing <paramref name="module"/> and boot <paramref name="phase"/>.</summary>
    public KoanBootException(Type module, string assembly, string version, string phase, Exception inner)
        : this(
            module,
            assembly,
            version,
            phase,
            inner,
            KoanFact.Create(
                Constants.Diagnostics.Codes.ModuleRejected,
                KoanFactKind.Rejection,
                KoanFactState.Rejected,
                module.FullName ?? module.Name,
                "Koan rejected a module during activation.",
                Constants.Diagnostics.Reasons.ModuleActivationFailed,
                "Fix the module activation failure or remove the module reference. Use lenient boot only for diagnosis.",
                assembly,
                $"bootstrap:{module.FullName ?? module.Name}:{phase}"))
    {
    }

    internal KoanBootException(
        Type module,
        string assembly,
        string version,
        string phase,
        Exception inner,
        KoanFact fact)
        : base($"Koan boot failed: module '{module.FullName ?? module.Name}' (assembly '{assembly}' {version}) threw during {phase}. " +
               Guidance(phase) +
               $"Inner: {inner.Message}", inner)
    {
        Module = module;
        Assembly = assembly;
        Version = version;
        Phase = phase;
        Fact = fact;
    }

    private static string Guidance(string phase)
        => phase.StartsWith(ManifestInvokerPhase, StringComparison.Ordinal)
            ? $"Set host configuration {KoanBootGate.LenientKey}=true (alias {KoanBootGate.LenientAlias}=1) to boot in degraded mode and surface this in the MODULES-FAILED boot report block instead. "
            : "A rejected constitution always fails closed: fix the module or remove its reference. ";

    /// <summary>The module type whose activation failed.</summary>
    public Type Module { get; }

    /// <summary>The simple name of the assembly that declares the failing module.</summary>
    public string Assembly { get; }

    /// <summary>The version of the assembly that declares the failing module.</summary>
    public string Version { get; }

    /// <summary>The boot phase in which the failure occurred (e.g. <c>register</c>, <c>manifest-invoker</c>).</summary>
    public string Phase { get; }

    /// <summary>The same redacted rejection fact projected by startup, health, and machine diagnostics.</summary>
    public KoanFact Fact { get; }
}
