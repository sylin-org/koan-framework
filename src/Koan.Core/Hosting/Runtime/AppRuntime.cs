using Koan.Core.Hosting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Hosting.Registry;
using Koan.Core.Logging;
using Koan.Core;
using Koan.Core.Provenance;
using Koan.Core.Observability;
using Koan.Core.Observability.Health;
using Koan.Core.Diagnostics;
using Koan.Core.Infrastructure;
using Koan.Core.Semantics;
using Koan.Core.Semantics.Contributions;

namespace Koan.Core.Hosting.Runtime;

internal sealed class AppRuntime : IAppRuntime
{
    private readonly IServiceProvider _sp;
    private readonly KoanRuntimeFactStore _runtimeFacts;
    private readonly KoanStartupTimelineState _timeline;
    private readonly IProvenanceRegistry _provenance;
    private readonly ILogger<AppRuntime>? _logger;
    private int _discovered;
    private int _started;

    public AppRuntime(
        IServiceProvider sp,
        KoanRuntimeFactStore runtimeFacts,
        KoanStartupTimelineState timeline,
        IProvenanceRegistry provenance,
        ILogger<AppRuntime>? logger = null)
    {
        _sp = sp;
        _runtimeFacts = runtimeFacts;
        _timeline = timeline;
        _provenance = provenance;
        _logger = logger;
    }

    public void Discover()
    {
        if (Interlocked.Exchange(ref _discovered, 1) != 0) return;

        var collectedFacts = new List<KoanFact>();
        try
        {
            var bootstrap = _sp.GetService<KoanBootstrapSnapshot>();
            if (bootstrap is not null)
            {
                collectedFacts.AddRange(bootstrap.Facts);
            }

            var registry = _provenance;
            var cfg = _sp.GetService<IConfiguration>();

            // Collect module information from the retained host constitution.
            CollectProvenance(registry, cfg, collectedFacts);
            if (_sp.GetService<SemanticContributionCompilationSnapshot>() is { } contributionSnapshot)
            {
                collectedFacts.AddRange(contributionSnapshot.ToFacts());
            }

            var provenance = registry.CurrentSnapshot;
            var modulePairs = provenance.Pillars
                .SelectMany(p => p.Modules)
                .GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.Key, string.IsNullOrWhiteSpace(g.First().Version) ? "unknown" : g.First().Version!))
                .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (_sp.GetService<SemanticHostConstitution>() is { } constitution)
            {
                modulePairs.AddRange(constitution.ActiveDescriptors.Select(static descriptor => (
                    descriptor.Id.ToString(),
                    string.IsNullOrWhiteSpace(descriptor.Version) ? "unknown" : descriptor.Version!)));
                modulePairs = modulePairs
                    .GroupBy(static pair => pair.Item1, StringComparer.OrdinalIgnoreCase)
                    .Select(static group => group.First())
                    .OrderBy(static pair => pair.Item1, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            var snapshot = KoanEnv.GetSnapshot(_sp);
            var runtimeVersion = ResolveRuntimeVersion(modulePairs);

            HealthSnapshot? healthSnapshot = null;
            try
            {
                var healthAggregator = _sp.GetService<IHealthAggregator>();
                healthSnapshot = healthAggregator?.GetSnapshot();
            }
            catch (Exception ex)
            {
                collectedFacts.Add(CollectionFailure(
                    "health",
                    typeof(IHealthAggregator),
                    ex,
                    "Koan could not collect the startup health snapshot."));
            }

            // StartupProbeService seeds the health snapshot on a background task that runs AFTER the host
            // starts, so at boot-report time the snapshot is typically empty even when probes ARE registered.
            // Capture how many contributors are registered so the report can honestly say "pending" rather
            // than fabricate an overall verdict the probes have not yet produced (H9 health-line race fix).
            var registeredProbes = 0;
            try { registeredProbes = _sp.GetService<IHealthRegistry>()?.All.Count ?? 0; }
            catch (Exception ex)
            {
                collectedFacts.Add(CollectionFailure(
                    "health-registry",
                    typeof(IHealthRegistry),
                    ex,
                    "Koan could not inspect registered health probes."));
            }

            var hostDescription = DescribeHost();
            var composition = TryBuildComposition(snapshot);
            collectedFacts.AddRange(composition.Facts);
            var factEnvelope = _runtimeFacts.Replace(collectedFacts, complete: true);
            var startupBlock = KoanConsoleBlocks.BuildStartupOverviewBlock(
                snapshot,
                hostDescription,
                modulePairs,
                runtimeVersion,
                bootstrap?.Registry,
                healthSnapshot,
                registeredProbes,
                composition.Line,
                factEnvelope);

            _timeline.Mark(KoanStartupStage.Discovered);
            var timeline = _timeline.GetSummary();

            if (_logger is not null)
            {
                if (timeline.HasValues)
                {
                    _logger.LogInformation("[K:PHASE] {Timeline}", KoanConsoleBlocks.FormatStartupPhases(timeline));
                }

                _logger.LogInformation("{Block}", startupBlock);
            }

            var show = !snapshot.IsProduction;
            var obs = _sp.GetService<Microsoft.Extensions.Options.IOptions<Koan.Core.Observability.ObservabilityOptions>>();
            if (!show)
                show = obs?.Value?.Enabled == true && obs.Value?.Traces?.Enabled == true;

            if (show && _logger is null)
            {
                try
                {
                    if (timeline.HasValues)
                    {
                        KoanStandardStreams.Diagnostics.WriteLine($"[K:PHASE] {KoanConsoleBlocks.FormatStartupPhases(timeline)}");
                    }
                    KoanStandardStreams.Diagnostics.Write(startupBlock);
                }
                catch
                {
                    // best-effort only
                }
            }
        }
        catch (Exception ex)
        {
            collectedFacts.Add(CollectionFailure(
                "startup-report",
                typeof(AppRuntime),
                ex,
                "Koan could not complete runtime fact collection."));
            _runtimeFacts.Replace(collectedFacts, complete: true);
        }
    }

    private void CollectProvenance(
        IProvenanceRegistry registry,
        IConfiguration? cfg,
        ICollection<KoanFact> facts)
    {
        if (cfg == null) return;

        var env = _sp.GetService<IHostEnvironment>();
        var hostEnv = env ?? new DefaultHostEnvironment();
        var retainedRuntime = _sp.GetService<SemanticModuleRuntime>();
        foreach (var retained in retainedRuntime?.Modules ?? [])
        {
            try
            {
                var module = registry.GetOrCreateModule("", retained.Id);
                retained.Report(module, cfg, hostEnv);
            }
            catch (Exception ex)
            {
                facts.Add(CollectionFailure(
                    $"provenance:{retained.GetType().FullName ?? retained.GetType().Name}",
                    retained.GetType(),
                    ex,
                    "A retained semantic module could not report its configuration provenance."));
            }
        }

        try
        {
            var core = registry.GetOrCreateModule("", "Sylin.Koan.Core");
            core.Describe(typeof(AppRuntime).Assembly.GetName().Version?.ToString());
            Orchestration.ServiceDiscoveryBootstrap.Report(core);
        }
        catch (Exception ex)
        {
            facts.Add(CollectionFailure(
                "provenance:Sylin.Koan.Core",
                typeof(AppRuntime),
                ex,
                "Core could not report its service-discovery provenance."));
        }

    }

    // P1.1: build the one-line composition verdict and write the resolved-twin lockfile. Best-effort
    // — a composition failure must never disrupt the boot report. Runs here (Discover) because _sp is
    // fully built; the resolved twin is a non-production artifact.
    private CompositionReport TryBuildComposition(KoanEnvironmentSnapshot snapshot)
    {
        try
        {
            var cfg = _sp.GetService<IConfiguration>();
            var contentRoot = _sp.GetService<IHostEnvironment>()?.ContentRootPath;
            var appName = string.IsNullOrWhiteSpace(snapshot.Application.Name) ? "app" : snapshot.Application.Name;

            var result = Composition.KoanCompositionSnapshot.BuildResult(_sp, appName, cfg);
            var resolved = result.Lockfile;
            if (!snapshot.IsProduction)
                Composition.KoanCompositionSnapshot.TryWriteResolvedTwin(resolved, contentRoot);

            var lockedPath = string.IsNullOrEmpty(contentRoot) ? null : Path.Combine(contentRoot!, "koan.lock.json");
            var locked = lockedPath is null ? null : Composition.KoanLockfileSerializer.TryReadFile(lockedPath);
            var comparison = Composition.KoanLockfileComparer.Compare(locked, resolved);

            // ARCH-0155: what the host exposes is retained for the start check, and compared with the project's reviewed file where it keeps one.
            var exposure = resolved.Exposure ?? [];
            _sp.GetService<Composition.KoanExposureRecord>()?.Set(exposure);
            var exposurePath = string.IsNullOrEmpty(contentRoot) ? null : Path.Combine(contentRoot!, Constants.Composition.ExposureFileName);
            var facts = result.Facts.Append(comparison.ToFact(resolved.Modules.Count));
            if (Composition.KoanExposureFile.Compare(exposurePath, exposure) is { } exposureFact) facts = facts.Append(exposureFact);
            return new CompositionReport(comparison.Format(resolved.Modules.Count), facts.ToArray());
        }
        catch (Exception ex)
        {
            // ARCH-0155: an exposure that could not be resolved is unknown, not empty; the start check decides on that.
            _sp.GetService<Composition.KoanExposureRecord>()?.Fail();
            return new CompositionReport(
                null,
                [CollectionFailure(
                    "composition",
                    typeof(Composition.KoanCompositionSnapshot),
                    ex,
                    "Koan could not collect the resolved composition snapshot.")]);
        }
    }

    private static KoanFact CollectionFailure(
        string subject,
        Type source,
        Exception exception,
        string summary)
        => KoanFact.Create(
            Constants.Diagnostics.Codes.CollectionFailed,
            KoanFactKind.Degradation,
            KoanFactState.CollectionFailed,
            subject,
            summary,
            Constants.Diagnostics.Reasons.ReporterFailed,
            "Inspect the named fact source and retry after correcting its reporting failure.",
            source.Assembly.GetName().Name ?? source.Name,
            $"diagnostics:{subject}:{exception.GetType().Name}");

    private string ResolveRuntimeVersion(IReadOnlyList<(string Name, string Version)> modules)
    {
        var coreVersion = modules.FirstOrDefault(m => string.Equals(m.Name, "Koan.Core", StringComparison.OrdinalIgnoreCase)).Version;
        if (!string.IsNullOrWhiteSpace(coreVersion) && !string.Equals(coreVersion, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            return coreVersion;
        }

        return typeof(AppRuntime).Assembly.GetName().Version?.ToString() ?? "unknown";
    }

    private string DescribeHost()
    {
        var hostEnv = _sp.GetService<IHostEnvironment>();
        var applicationName = hostEnv?.ApplicationName ?? "Koan";

        var webHostEnvType = Type.GetType("Microsoft.AspNetCore.Hosting.IWebHostEnvironment, Microsoft.AspNetCore.Hosting.Abstractions", throwOnError: false);
        if (webHostEnvType is not null && _sp.GetService(webHostEnvType) is not null)
        {
            return $"ASP.NET Core ({applicationName})";
        }

        return $"Generic Host ({applicationName})";
    }

    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0) return;

        // No-op by default; features (e.g., data) can hook into hosted services for start-up work.
        // Keep best-effort guards and avoid throwing during host start.
        try { /* intentional no-op */ } catch { }
    }
}

/// <summary>
/// Simple default implementation of IHostEnvironment for fallback scenarios
/// </summary>
internal class DefaultHostEnvironment : IHostEnvironment
{
    public string ApplicationName { get; set; } = "KoanApp";
    public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
    public string EnvironmentName { get; set; } = Microsoft.Extensions.Hosting.Environments.Production;
}
