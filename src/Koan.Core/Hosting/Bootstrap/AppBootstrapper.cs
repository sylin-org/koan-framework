using Koan.Core.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Koan.Core;
using Koan.Core.Hosting.Modules;
using Koan.Core.Hosting.Registry;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Koan.Core.Diagnostics;
using Koan.Core.Composition;
using Koan.Core.Infrastructure;
using Koan.Core.Semantics;

namespace Koan.Core.Hosting.Bootstrap;

// Greenfield bootstrapper: compiles and activates the modules present in the host constitution.
public static class AppBootstrapper
{
    private static KoanFact RejectionFact(Type module, string assembly, string phase)
        => KoanFact.Create(
            Constants.Diagnostics.Codes.ModuleRejected,
            KoanFactKind.Rejection,
            KoanFactState.Rejected,
            module.FullName ?? module.Name,
            "Koan rejected a module during activation.",
            Constants.Diagnostics.Reasons.ModuleActivationFailed,
            "Fix the module activation failure or remove the module reference. Use lenient boot only for diagnosis.",
            assembly,
            $"bootstrap:{module.FullName ?? module.Name}:{phase}");

    private static void WriteFailure(Type module, string assembly, string phase, Exception ex)
    {
        // Console.Error is the only diagnostic channel available at InitializeModules time
        // (no ILogger yet) — precedent: EmitAssemblySummary writes to Console. Mirrors
        // KoanBackgroundServiceOrchestrator's unconditional LogError on startup failure.
        Console.Error.WriteLine($"[KOAN] BOOT-FAILED module={module.FullName ?? module.Name} assembly={assembly} phase={phase}");
        Console.Error.WriteLine(ex.ToString());
    }

    public static void InitializeModules(IServiceCollection services)
    {
        var semanticSession = SemanticCompositionSession.GetOrCreate(services);

        // Activated modules are only half a host: their typed contributions (scope, AI providers, discovery
        // sources) compile when the outermost composition lease completes. Outside a lease, activation would leave
        // an active Tenancy on ScopePlan.Empty with no error (NK-034), so module initialization always runs
        // as the complete composition.
        if (!semanticSession.IsComposing && !semanticSession.IsFrozen)
        {
            Koan.Core.ServiceCollectionExtensions.AddKoan(services);
            return;
        }

        if (!semanticSession.TryBeginModuleInitialization()) return;

        try
        {
            InitializeModulesCore(services, semanticSession);
        }
        catch (Exception exception)
        {
            semanticSession.FailModuleInitialization(exception);
            throw;
        }
    }

    private static void InitializeModulesCore(
        IServiceCollection services,
        SemanticCompositionSession semanticSession)
    {
        using var composition = Composition.KoanCompositionScope.Enter(services);
        semanticSession.Timeline.Mark(KoanStartupStage.ComposeStarted);
        // This compose's report: the failures and facts it records belong to this host alone.
        var failures = new List<ModuleFailure>();
        var facts = new List<KoanFact>();
        // The closure of loaded and referenced assemblies is a fact about the process, computed once (T3).
        var verboseAssemblies = string.Equals(Environment.GetEnvironmentVariable("KOAN_VERBOSE_ASSEMBLIES"), "1", StringComparison.OrdinalIgnoreCase);
        var closure = AssemblyClosure(semanticSession.ManifestLoader);
        EmitAssemblySummary(KoanStandardStreams.Diagnostics, closure.Log.ToList(), closure.Discovered.ToList(), verboseAssemblies, closure.LenientSkips);

        // Manifest-loader failures are facts about the process's closure. Every host composed from it, cached or
        // not, reports them; whether the host may still start is its own configuration's decision (KoanBootGate).
        foreach (var failure in closure.ManifestFailures)
        {
            failures.Add(failure.ToModuleFailure());
            facts.Add(failure.Fact);
        }

        // Build provenance is host-owned application composition, not assembly discovery. Register it
        // before pillar modules so provider elections can distinguish direct intent from
        // transitive module presence without probing the load graph.
        var applicationAssembly = Assembly.GetEntryAssembly();
        var referenceManifest = KoanApplicationReferenceManifest.Load(applicationAssembly);

        var serviceDiscoveryAdapters = KoanRegistry.GetServiceDiscoveryAdapters();
        var semanticDescriptors = KoanRegistry.GetSemanticModuleDescriptors();

        // Filter and validate every descriptor before invoking any factory, then complete the entire
        // construction barrier before registration begins.
        var constitution = SemanticActivationCompiler.Compile(referenceManifest, semanticDescriptors, applicationAssembly);
        facts.AddRange(constitution.ToFacts());
        var semanticModules = SemanticModuleRuntime.Create(constitution);
        semanticSession.CompleteModuleInitialization(referenceManifest, constitution, semanticModules);
        if (semanticModules.Modules.Count > 0)
        {
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, KoanModuleHost>());
        }

        // Only register service-discovery adapters belonging to active constitution assemblies (ARCH-0138/ARCH-0139).
        var activeDiscoveryAdapters = FilterActiveDiscoveryAdapters(constitution, serviceDiscoveryAdapters);
        Koan.Core.Orchestration.ServiceDiscoveryBootstrap.RegisterDiscovered(services, activeDiscoveryAdapters);

        // One retained instance owns registration, startup, composition evidence, and provenance.
        // A registration failure rejects the compiled constitution; there is no partial/legacy lane.
        try
        {
            semanticModules.Register(services);
        }
        catch (SemanticModuleRuntime.SemanticRuntimeException exception)
        {
            var moduleType = semanticModules.GetModule(exception.Problem.Owner).GetType();
            var assembly = moduleType.Assembly.GetName();
            var cause = exception.InnerException ?? exception;
            WriteFailure(moduleType, assembly.Name ?? "<unknown>", "register", exception);
            throw new KoanBootException(
                moduleType,
                assembly.Name ?? "<unknown>",
                assembly.Version?.ToString() ?? "unknown",
                "register",
                cause,
                RejectionFact(moduleType, assembly.Name ?? "<unknown>", "register"));
        }

        // The host's one boot report: the boot banner renders its MODULES-FAILED block and KoanBootGate decides
        // from it whether a host with manifest-loader failures may start.
        var registrySummary = BuildRegistrySummary(semanticModules, activeDiscoveryAdapters, failures);
        services.AddSingleton(new KoanBootstrapSnapshot(registrySummary, facts.ToArray(), closure.ManifestFailures));

        semanticSession.Timeline.Mark(KoanStartupStage.Composed);
    }

    private static IReadOnlyCollection<KoanRegistry.ServiceDiscoveryAdapterDescriptor> FilterActiveDiscoveryAdapters(
        SemanticHostConstitution constitution,
        KoanRegistry.ServiceDiscoveryAdapterDescriptor[] adapters)
    {
        if (constitution.IsDegraded || adapters.Length == 0) return adapters;

        var active = constitution.ActiveDescriptors
            .Select(static descriptor => descriptor.ImplementationType.Assembly)
            .ToHashSet();
        var inactive = constitution.InactiveDescriptors
            .Select(static descriptor => descriptor.ImplementationType.Assembly)
            .Where(assembly => !active.Contains(assembly))
            .ToHashSet();
        return inactive.Count == 0
            ? adapters
            : adapters.Where(adapter => !inactive.Contains(adapter.ServiceType.Assembly)).ToArray();
    }

    /// <summary>The build-embedded module manifest resource (one <c>Koan.*</c> assembly name per line). Emitted
    /// by <c>build/Sylin.Koan.Core.targets</c> from the same <c>@(ReferencePath)</c> Koan-filter as the
    /// composition lockfile, into the app assembly — so it survives single-file bundling.</summary>
    internal const string ModuleManifestResourceName = Constants.Composition.ModuleManifestResourceName;

    /// <summary>
    /// Loads every <c>Koan.*</c> assembly named in the entry assembly's embedded <see cref="ModuleManifestResourceName"/>
    /// — the build-time intent manifest that survives single-file bundling (unlike loose DLLs, whose directory is
    /// empty, and the .deps.json, whose <c>DependencyContext.Default</c> is null when bundled). Reference=Intent
    /// connectors are listed here even when no symbol uses them. <see cref="Assembly.Load(AssemblyName)"/> is a
    /// no-op for already-loaded assemblies, so this runs unconditionally. Returns the count of lenient skips.
    /// </summary>
    // internal + injectable source so EmbeddedModuleManifestSpec can exercise the read/parse/load path against a
    // test assembly carrying a planted manifest (InternalsVisibleTo: Koan.Tests.Integration.Bootstrap).
    internal static int LoadIntentModulesFromManifest(Func<Assembly, bool, bool> addAsm, Assembly? source = null)
    {
        var skips = 0;
        try
        {
            var entry = source ?? Assembly.GetEntryAssembly();
            using var stream = entry?.GetManifestResourceStream(ModuleManifestResourceName);
            if (stream is null) return 0; // consumer didn't import the Koan build targets — other prongs run
            using var reader = new StreamReader(stream);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                var name = line.Trim();
                if (name.Length == 0 || ShouldSkipManifestAssembly(name)) continue;
                // TIER A: a named-but-unloadable module is counted, not fatal; a manifest-loader failure is fatal.
                TryScan(() => Assembly.Load(new AssemblyName(name)), a => addAsm(a, /* isDiscovery: */ true), out var skipped);
                if (skipped) skips++;
            }
        }
        catch (Exception exception) when (exception is not KoanBootException)
        {
            skips++; /* manifest unreadable — fall back to the other prongs */
        }
        return skips;
    }

    private static bool ShouldSkipManifestAssembly(string name)
        => name.StartsWith("System.", StringComparison.OrdinalIgnoreCase)
           || string.Equals(name, "System", StringComparison.OrdinalIgnoreCase)
           || name.StartsWith("Microsoft.", StringComparison.OrdinalIgnoreCase)
           || string.Equals(name, "Microsoft", StringComparison.OrdinalIgnoreCase)
           || string.Equals(name, "netstandard", StringComparison.OrdinalIgnoreCase)
           || string.Equals(name, "mscorlib", StringComparison.OrdinalIgnoreCase);

    private static readonly object ClosureGate = new();
    private static AssemblyClosureResult? _closure;

    /// <summary>
    /// The closure of loaded and referenced assemblies, with every assembly in it handed to the manifest loader once.
    /// These are facts about the process's types, not about a host, so one owner computes them once and every later
    /// boot reuses them. A boot that finds more loaded assemblies than the last computation saw computes again, and
    /// an <c>Assembly.Load</c> that failed is not retried by the next boot. Per-host filtering stays per host. The
    /// manifest-loader failures the computation observed travel on the result, so every host that reuses it reports
    /// them. A composition that replaces the manifest loader (<see cref="SemanticCompositionSession.ManifestLoader"/>)
    /// computes its own closure and never shares it.
    /// </summary>
    private static AssemblyClosureResult AssemblyClosure(Action<Assembly>? loaderOverride)
    {
        var cacheable = loaderOverride is null;
        lock (ClosureGate)
        {
            if (cacheable && _closure is { } known && known.LoadedCount == AppDomain.CurrentDomain.GetAssemblies().Length)
                return known with { Discovered = [] };

            var computed = ComputeAssemblyClosure(loaderOverride);
            if (cacheable) _closure = computed;
            return computed;
        }
    }

    private static AssemblyClosureResult ComputeAssemblyClosure(Action<Assembly>? loaderOverride)
    {
        // Build a closure of loaded + referenced assemblies and populate AssemblyCache
        var set = new Dictionary<string, Assembly>(StringComparer.OrdinalIgnoreCase);
        var cache = AssemblyCache.Instance;
        var assemblyLog = new List<(Assembly Assembly, string LoadContext)>();
        var discoveredAssemblies = new List<Assembly>();
        // TIER A (fail-fast.json): assembly-closure load failures stay LENIENT — Assembly.Load of
        // referenced names routinely fails for legitimate reasons (ref-only/trimmed/platform-specific
        // assemblies; Spring @ConditionalOnClass / ReflectionTypeLoadException precedent) — but are now
        // COUNTED and surfaced in the KOAN_VERBOSE_ASSEMBLIES output instead of vanishing entirely.
        var lenientAssemblySkips = 0;
        var manifestFailures = new List<ManifestLoaderFailure>();

        bool AddAsm(Assembly a, bool isDiscovery = false)
        {
            string name;
            try
            {
                name = a.GetName().Name ?? "";
            }
            catch (CultureNotFoundException)
            {
                // Assembly.GetName() materializes the culture, and a globalization-invariant process
                // cannot construct one for a satellite resource assembly (Microsoft.Data.SqlClient ships
                // eleven). A satellite carries resources and no code, so it is never a Koan module —
                // skip it on the same lenient terms as an unresolvable reference, rather than letting a
                // localized dependency abort discovery for the whole application.
                lenientAssemblySkips++;
                return false;
            }

            if (!set.ContainsKey(name))
            {
                set[name] = a;
                cache.AddAssembly(a); // Cache for reuse by other components
                var alc = AssemblyLoadContext.GetLoadContext(a)?.Name ?? "<default>";
                assemblyLog.Add((a, alc));
                if (isDiscovery)
                {
                    discoveredAssemblies.Add(a);
                }
                InvokeManifestLoader(a, loaderOverride, manifestFailures);
                return true;
            }
            return false;
        }

        foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) AddAsm(a);
        if (Assembly.GetEntryAssembly() is { } entry) AddAsm(entry);
        if (Assembly.GetExecutingAssembly() is { } exec) AddAsm(exec);

        var changed = true; var guard = 0;
        while (changed && guard++ < 5)
        {
            changed = false;
            var current = set.Values.ToList();
            foreach (var asm in current)
            {
                AssemblyName[] refs;
                try { refs = asm.GetReferencedAssemblies(); } catch { lenientAssemblySkips++; continue; }
                foreach (var rn in refs)
                {
                    if (set.ContainsKey(rn.Name!)) continue;
                    // TIER A: an absent reference is a counted skip; a manifest-loader failure is not (ARCH-0138).
                    if (TryScan(() => Assembly.Load(rn), a => AddAsm(a), out var skipped)) changed = true;
                    if (skipped) lenientAssemblySkips++;
                }
            }
        }

        // Reference=Intent modules (X-aot-substrate). A connector referenced via <ProjectReference> but never
        // symbol-used is omitted from the compiled metadata (so the reference fixpoint above can't see it), and
        // under a single-file publish it leaves no loose Koan.*.dll on disk to scan. The build embeds the Koan
        // module list (the same @(ReferencePath) Koan-filter that drives the composition lockfile) as the
        // "koan.modules.manifest" resource in the app assembly — which DOES survive single-file bundling, unlike
        // the loose DLLs and the .deps.json (DependencyContext.Default is null under single-file). Load each.
        // Assembly.Load is a no-op for already-loaded assemblies, so this is safe to run unconditionally.
        lenientAssemblySkips += LoadIntentModulesFromManifest(AddAsm);

        // Loose Koan.*.dll fallback: a directory deployment that drops a module assembly NOT in the embedded
        // manifest (e.g. a side-loaded plugin, or a consumer that doesn't import the Koan build targets) is
        // still discovered. No-op under single-file (no loose DLLs).
        try
        {
            var baseDir = AppContext.BaseDirectory;
            foreach (var file in Directory.GetFiles(baseDir, "Koan.*.dll"))
            {
                // TIER A: a bad file is a counted skip; a manifest-loader failure is not (ARCH-0138).
                TryScan(
                    () =>
                    {
                        var asmName = AssemblyName.GetAssemblyName(file);
                        return set.ContainsKey(asmName.Name!) ? null : Assembly.Load(asmName);
                    },
                    a => AddAsm(a, isDiscovery: true),
                    out var skipped);
                if (skipped) lenientAssemblySkips++;
            }
        }
        catch (Exception exception) when (exception is not KoanBootException)
        {
            lenientAssemblySkips++; /* TIER A: ignore base-dir scan failure, counted */
        }


        return new AssemblyClosureResult(
            assemblyLog,
            discoveredAssemblies,
            lenientAssemblySkips,
            AppDomain.CurrentDomain.GetAssemblies().Length,
            manifestFailures.ToArray());
    }

    private sealed record AssemblyClosureResult(
        IReadOnlyList<(Assembly Assembly, string LoadContext)> Log,
        IReadOnlyList<Assembly> Discovered,
        int LenientSkips,
        int LoadedCount,
        IReadOnlyList<ManifestLoaderFailure> ManifestFailures);

    /// <summary>
    /// The one tolerance policy of the scan prongs (ARCH-0138). <paramref name="load"/> failing (an absent reference,
    /// an unreadable file, a named-but-unloadable module) is a counted skip. A <see cref="KoanBootException"/> from
    /// <paramref name="add"/> is a boot failure, never a skip, so it propagates. A null load result means there is
    /// nothing to scan.
    /// </summary>
    internal static bool TryScan(Func<Assembly?> load, Func<Assembly, bool> add, out bool skipped)
    {
        skipped = false;
        Assembly? assembly;
        try
        {
            assembly = load();
        }
        catch (Exception exception) when (exception is not KoanBootException)
        {
            skipped = true;
            return false;
        }

        if (assembly is null) return false;
        try
        {
            return add(assembly);
        }
        catch (Exception exception) when (exception is not KoanBootException)
        {
            skipped = true;
            return false;
        }
    }

    // internal (not private) so AssemblySummaryVerboseGateSpec can pin the KOAN_VERBOSE_ASSEMBLIES gate
    // directly (InternalsVisibleTo: Koan.Tests.Integration.Bootstrap) without booting a full host. The caller
    // names the writer, so a spec reads its own buffer instead of swapping the process-wide Console.Out.
    internal static void EmitAssemblySummary(
        TextWriter output,
        List<(Assembly Assembly, string LoadContext)> assemblyLog,
        List<Assembly> discoveredAssemblies,
        bool verboseAssemblies,
        int lenientAssemblySkips)
    {
        // The raw ASSEMBLIES|… lines and the assembly-scan JSON payload are machine-oriented diagnostics.
        // Keep stdout human by default — the module inventory already appears in the KoanConsoleBlocks boot
        // report — and surface this whole block only under KOAN_VERBOSE_ASSEMBLIES (H9).
        if (!verboseAssemblies) return;

        static string Classify(Assembly asm)
        {
            var name = asm.GetName().Name ?? "";
            if (name.StartsWith("Koan", StringComparison.OrdinalIgnoreCase)) return "koan";
            if (name.StartsWith("OpenTelemetry", StringComparison.OrdinalIgnoreCase)) return "telemetry";
            if (name.StartsWith("Microsoft.AspNetCore", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Microsoft.Extensions", StringComparison.OrdinalIgnoreCase)) return "aspnet";
            if (name.StartsWith("System", StringComparison.OrdinalIgnoreCase) || name.Equals("netstandard", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase)) return "coreclr";
            return "thirdParty";
        }

        var assemblies = assemblyLog.Select(entry => entry.Assembly).Distinct().ToList();
        var breakdown = assemblies
            .GroupBy(Classify)
            .OrderBy(g => g.Key)
            .ToDictionary(g => g.Key, g => g.Count());

        var breakdownText = string.Join(" ", breakdown.Select(kvp => $"{kvp.Key}={kvp.Value}"));
        output.WriteLine($"ASSEMBLIES|loaded={assemblies.Count} {breakdownText}");

        if (discoveredAssemblies.Count > 0)
        {
            var delta = string.Join(", ", discoveredAssemblies.Select(a =>
            {
                var name = a.GetName();
                return $"{name.Name}({name.Version})";
            }));
            output.WriteLine($"ASSEMBLIES|new={delta}");
        }

        var payload = new AssemblyScanSummary(
            Event: "assembly-scan",
            Loaded: assemblies.Count,
            Categories: breakdown,
            Discovered: discoveredAssemblies.Select(a => a.GetName().Name ?? "").ToArray());
        output.WriteLine(
            JsonSerializer.Serialize(payload, AssemblyScanJsonContext.Default.AssemblyScanSummary));

        // TIER A counts (fail-fast.json): absent/unloadable references skipped during closure are
        // no longer silent — surface them here alongside the assembly listing.
        output.WriteLine($"ASSEMBLIES|lenientSkips={lenientAssemblySkips}");
        foreach (var entry in assemblyLog.OrderBy(a => a.Assembly.GetName().Name, StringComparer.OrdinalIgnoreCase))
        {
            var name = entry.Assembly.GetName();
            output.WriteLine($"ASSEMBLY|{name.Name} {name.Version} :: ALC={entry.LoadContext}");
        }
    }

    private static RegistrySummarySnapshot BuildRegistrySummary(
        SemanticModuleRuntime modules,
        IReadOnlyCollection<KoanRegistry.ServiceDiscoveryAdapterDescriptor> serviceDiscoveryAdapters,
        IReadOnlyList<ModuleFailure> failures)
    {
        static string ClassifyNamespace(Type type)
        {
            var ns = type.Namespace;
            if (string.IsNullOrWhiteSpace(ns)) return "global";
            var parts = ns.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                return string.Join('.', parts.Take(2));
            }
            return parts[0];
        }

        var moduleTypes = modules.ImplementationTypes;
        var moduleBreakdown = moduleTypes
            .GroupBy(ClassifyNamespace)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Namespace: g.Key, Count: g.Count()))
            .ToArray();

        return new RegistrySummarySnapshot(
            moduleTypes.Count,
            moduleBreakdown,
            serviceDiscoveryAdapters.Count,
            failures.ToArray());
    }

    private static readonly Lazy<(Type LoaderType, Action<Assembly> Invoke)?> ManifestInvoker = new(CreateManifestInvoker);

    private static void InvokeManifestLoader(
        Assembly assembly,
        Action<Assembly>? loaderOverride,
        List<ManifestLoaderFailure> failures)
    {
        if (ManifestInvoker.Value is not { } loader) return;
        RunManifestLoader(loader.LoaderType, loaderOverride ?? loader.Invoke, assembly, failures);
    }

    private static (Type LoaderType, Action<Assembly> Invoke)? CreateManifestInvoker()
    {
        try
        {
            var loaderType = typeof(AppBootstrapper).Assembly.GetType("Koan.Core.Hosting.Bootstrap.RegistryManifestLoader");
            if (loaderType is null) return null;
            var method = loaderType.GetMethod("PopulateFromAssembly", BindingFlags.Public | BindingFlags.Static);
            if (method is null) return null;
            return (loaderType, inner => method.Invoke(null, new object?[] { inner }));
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The TIER B (fail-fast.json) manifest-invoker wrapper. <paramref name="invokeLoader"/> is the inner
    /// per-assembly loader call — normally the reflected <c>RegistryManifestLoader.PopulateFromAssembly</c>,
    /// or the composition's <see cref="SemanticCompositionSession.ManifestLoader"/>. A failure is recorded on the
    /// closure and never thrown here: the closure is a process fact, and whether a host may start with it is decided
    /// per host by <see cref="KoanBootGate"/> from that host's configuration.
    /// </summary>
    private static void RunManifestLoader(
        Type loaderType,
        Action<Assembly> invokeLoader,
        Assembly asm,
        List<ManifestLoaderFailure> failures)
    {
        // A failure of the manifest-invoker itself can silently no-op the ENTIRE framework (nothing is ever
        // discovered). Per-type and ReflectionTypeLoadException leniency already lives INSIDE PopulateFromAssembly,
        // so an exception escaping to here is a framework bug.
        try { invokeLoader(asm); }
        catch (Exception ex)
        {
            var actual = (ex as TargetInvocationException)?.InnerException ?? ex;
            var phase = $"{KoanBootException.ManifestInvokerPhase}(scanning '{asm.GetName().Name}')";
            var asmName = loaderType.Assembly.GetName();
            var assemblyName = asmName.Name ?? "<unknown>";
            WriteFailure(loaderType, assemblyName, phase, actual);
            failures.Add(new ManifestLoaderFailure(
                loaderType,
                assemblyName,
                asmName.Version?.ToString() ?? "unknown",
                phase,
                actual,
                RejectionFact(loaderType, assemblyName, phase)));
        }
    }
}

/// <summary>
/// A failure of the registry manifest loader observed while the process's assembly closure was computed. It travels on
/// the closure, so every host composed from that closure reports it and decides on its own whether to start.
/// </summary>
internal sealed record ManifestLoaderFailure(
    Type Loader,
    string Assembly,
    string Version,
    string Phase,
    Exception Error,
    KoanFact Fact)
{
    public ModuleFailure ToModuleFailure() => new(Loader.FullName ?? Loader.Name, Assembly, Phase, Error.Message);

    public KoanBootException ToException() => new(Loader, Assembly, Version, Phase, Error, Fact);
}

internal readonly record struct RegistrySummarySnapshot(
    int Modules,
    IReadOnlyList<(string Namespace, int Count)> ModuleBreakdown,
    int ServiceDiscoveryAdapters,
    IReadOnlyList<ModuleFailure> ModuleFailures);

/// <summary>
/// A boot-time module failure recorded into the registry summary so the boot report can render a
/// MODULES-FAILED block (Track F · fail-fast.json). Populated in BOTH fail-fast and lenient modes —
/// in fail-fast the host also throws <see cref="KoanBootException"/>; in lenient mode the recorded
/// entry is the only visibility the operator gets.
/// </summary>
internal readonly record struct ModuleFailure(string Module, string Assembly, string Phase, string Error);
