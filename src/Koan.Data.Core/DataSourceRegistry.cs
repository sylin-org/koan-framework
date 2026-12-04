using System;
using System.Collections.Immutable;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Koan.Core.Providers;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Core;

/// <summary>
/// Registry for data sources discovered from configuration or registered programmatically.
///
/// Sources are named configurations that define adapter, connection string, and adapter-specific settings.
/// Discovered from "<see cref="ConfigurationConstants.Sources.Section"/>:{name}" configuration sections.
///
/// Example configuration:
/// {
///   "Koan": {
///     "Data": {
///       "Sources": {
///         "Analytics": {
///           "Adapter": "sqlserver",
///           "ConnectionString": "Server=analytics-db;...",
///           "MaxPageSize": "500"
///         }
///       }
///     }
///   }
/// }
/// </summary>
public sealed class DataSourceRegistry
{
    private readonly object _gate = new();
    private readonly Koan.Core.Concurrency.BoundedMemo<PlanKey, DataSourcePlan> _plans;
    private readonly int _sourceCapacity;
    private ImmutableDictionary<string, SourceDefinition> _sources =
        ImmutableDictionary.Create<string, SourceDefinition>(StringComparer.OrdinalIgnoreCase);
    private int _frozen;
    private Func<string, string, string?>? _physicalIdentity;

    // The (registry, source, adapter) keys this thread is minting, so a provider that re-enters the registry while it
    // resolves its store gets a provisional plan instead of recursing into its own mint.
    [ThreadStatic] private static HashSet<(DataSourceRegistry, PlanKey)>? Minting;

    public DataSourceRegistry() : this(Constants.Defaults.SourceEntries, Constants.Defaults.SourcePlanEntries) { }

    internal DataSourceRegistry(int sourceEntries, int sourcePlanEntries)
    {
        if (sourceEntries <= 0) throw new ArgumentOutOfRangeException(nameof(sourceEntries));
        if (sourcePlanEntries <= 0) throw new ArgumentOutOfRangeException(nameof(sourcePlanEntries));
        _sourceCapacity = sourceEntries;
        _plans = new Koan.Core.Concurrency.BoundedMemo<PlanKey, DataSourcePlan>(sourcePlanEntries);
    }

    /// <summary>
    /// Definition of a data source with adapter and settings.
    /// </summary>
    /// <param name="Name">Source name (e.g., "Analytics", "Backup")</param>
    /// <param name="Adapter">Adapter identifier (e.g., "sqlserver", "mongodb")</param>
    /// <param name="ConnectionString">Connection string for this source</param>
    /// <param name="Settings">Adapter-specific settings (e.g., MaxPageSize, CommandTimeout)</param>
    /// <param name="StorageLifecycle">Whether Koan may mutate the physical storage shape</param>
    /// <param name="Access">Whether Koan may mutate mapped data</param>
    /// <param name="ReadLanes">Provider-enforced read routes owned by this source</param>
    public sealed record SourceDefinition(
        string Name,
        string Adapter,
        string ConnectionString,
        IReadOnlyDictionary<string, string> Settings,
        StorageLifecycle StorageLifecycle = StorageLifecycle.Managed,
        DataSourceAccess Access = DataSourceAccess.ReadWrite,
        IReadOnlyDictionary<string, ReadLaneDefinition>? ReadLanes = null)
    {
        /// <summary><c>Koan:Data:Sources:{name}:Layout</c> (DATA-0183); null honours each Entity's declaration.</summary>
        public StorageLayout? Layout { get; init; }

        /// <summary><c>Koan:Data:Sources:{name}:ReadOnly</c> (DATA-0183); null honours each Entity's declaration.
        /// Never loosens <see cref="Access"/>.</summary>
        public bool? ReadOnly { get; init; }
    }

    public sealed record ReadLaneDefinition(
        string Name,
        string ConnectionString,
        IReadOnlyDictionary<string, string> Settings);

    /// <summary>
    /// Auto-discover sources from IConfiguration at "<see cref="ConfigurationConstants.Sources.Section"/>:{name}".
    /// Always ensures "Default" source exists (even if empty).
    /// </summary>
    /// <param name="config">Configuration to scan for sources</param>
    /// <param name="logger">Optional logger for diagnostics</param>
    public void DiscoverFromConfiguration(IConfiguration config, ILogger? logger = null)
        => DiscoverFromConfiguration(config, new ProviderElections(config), logger);

    internal void DiscoverFromConfiguration(IConfiguration config, ProviderElections elections, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(elections);

        var sourcesSection = config.GetSection(ConfigurationConstants.Sources.Section);

        foreach (var sourceConfig in sourcesSection.GetChildren())
        {
            var sourceName = sourceConfig.Key;
            var adapter = sourceConfig[ConfigurationConstants.Sources.Adapter];
            if (string.IsNullOrWhiteSpace(adapter))
            {
                adapter = string.Equals(sourceName, "Default", StringComparison.OrdinalIgnoreCase)
                    ? elections.Get("Data", "Default") ?? elections.Get("Data")
                    : elections.Get("Data", sourceName);
            }

            var connectionString = sourceConfig[ConfigurationConstants.Sources.Connection] ?? "";
            var storageLifecycle = ReadPolicyValue(
                sourceConfig,
                ConfigurationConstants.Sources.StorageLifecycle,
                StorageLifecycle.Managed);
            var access = ReadPolicyValue(
                sourceConfig,
                ConfigurationConstants.Sources.Access,
                DataSourceAccess.ReadWrite);
            var layout = ReadOptionalPolicyValue<StorageLayout>(sourceConfig, ConfigurationConstants.Sources.Layout);
            var entityReadOnly = ReadOptionalBoolean(sourceConfig, ConfigurationConstants.Sources.ReadOnly);
            var readLanes = ReadLanes(sourceConfig);

            // Skip sources without explicit adapter (unless it's Default)
            if (string.IsNullOrWhiteSpace(adapter) &&
                !string.Equals(sourceName, "Default", StringComparison.OrdinalIgnoreCase))
            {
                logger?.LogWarning(
                    "Source '{SourceName}' has no adapter configured, skipping auto-discovery",
                    sourceName);
                continue;
            }

            // Policy is compiled separately; only adapter-owned values remain in Settings.
            var settings = sourceConfig.GetChildren()
                .Where(c => !IsFrameworkSourceKey(c.Key))
                .ToDictionary(
                    c => c.Key,
                    c => c.Value ?? "",
                    StringComparer.OrdinalIgnoreCase);

            RegisterSource(new SourceDefinition(
                sourceName,
                adapter ?? "",
                connectionString,
                settings,
                storageLifecycle,
                access,
                readLanes)
            {
                Layout = layout,
                ReadOnly = entityReadOnly
            });

            logger?.LogDebug(
                "Discovered source '{SourceName}' with adapter '{Adapter}'",
                sourceName,
                adapter ?? "(none)");
        }

        // Register named sources declared under Koan:Providers:Data.<Source> / Koan:Providers:Data:<Source>
        // when not already explicitly configured under Koan:Data:Sources:<Name>.
        foreach (var (subKey, provider) in elections.GetSubKeys("Data"))
        {
            if (string.Equals(subKey, "Default", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!_sources.ContainsKey(subKey))
            {
                RegisterSource(new SourceDefinition(
                    subKey,
                    provider,
                    "",
                    new Dictionary<string, string>()));

                logger?.LogDebug(
                    "Discovered source '{SourceName}' with adapter '{Adapter}' from Koan:Providers",
                    subKey,
                    provider);
            }
        }

        // Always ensure "Default" source exists (may have empty adapter → resolved by priority)
        if (!_sources.ContainsKey("Default"))
        {
            var defaultAdapter = elections.Get("Data")
                ?? elections.Get("Data", "Default")
                ?? "";

            RegisterSource(new SourceDefinition(
                "Default",
                defaultAdapter,
                "",
                new Dictionary<string, string>()));

            logger?.LogDebug(
                string.IsNullOrEmpty(defaultAdapter)
                    ? "Created implicit 'Default' source with no adapter (uses priority resolution)"
                    : "Created 'Default' source with adapter '{Adapter}' from Koan:Providers",
                defaultAdapter);
        }
    }

    /// <summary>
    /// Register a source while the registry owner is composing its finite source set.
    /// </summary>
    /// <param name="source">Source definition to register</param>
    /// <exception cref="ArgumentException">Thrown when source name is empty</exception>
    public void RegisterSource(SourceDefinition source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (string.IsNullOrWhiteSpace(source.Name))
            throw new ArgumentException("Source name cannot be empty", nameof(source));

        var declaration = source with
        {
            Settings = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
                new Dictionary<string, string>(source.Settings, StringComparer.OrdinalIgnoreCase)),
            ReadLanes = FreezeReadLanes(source.ReadLanes)
        };
        lock (_gate)
        {
            if (Volatile.Read(ref _frozen) != 0)
                throw new InvalidOperationException(
                    $"Data source '{source.Name}' cannot be registered after host composition. " +
                    "Declare it in the initial source configuration before AddKoan() completes.");
            if (_sources.ContainsKey(source.Name))
                throw new InvalidOperationException(
                    $"Data source '{source.Name}' is already declared. One host cannot replace a source decision.");
            if (_sources.Count >= _sourceCapacity)
                throw new InvalidOperationException(
                    $"The host source catalog reached its configured limit of {_sourceCapacity}. " +
                    "Reduce the declared source set or increase Koan Data Runtime SourceEntries.");
            _sources = _sources.Add(source.Name, declaration);
        }
    }

    /// <summary>Freezes the complete source decision set. A frozen registry is read-only and lock-free.</summary>
    internal void Freeze() => Interlocked.Exchange(ref _frozen, 1);

    /// <summary>
    /// Binds how the host resolves a source's physical store: the elected provider's
    /// <see cref="Abstractions.IRecordStoreFactory.ResolveStoreIdentity"/>, through its own route resolution. Bound once,
    /// at host composition; a registry with no binding keeps the declared identity.
    /// </summary>
    internal void BindPhysicalIdentity(Func<string, string, string?> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);
        if (Interlocked.CompareExchange(ref _physicalIdentity, resolve, null) is not null)
            throw new InvalidOperationException("The host already bound how source plans resolve their physical store.");
    }

    /// <summary>
    /// Returns the one immutable plan for a source and an already elected adapter. The plan is minted once, from the
    /// physical store the provider resolves for that source (NK-060), and every consumer (adapter resolution, the route
    /// authority, cutover, the operation horizon, Direct) receives the same plan. Raw connection material is reduced to a
    /// one-way identity and is never retained by the plan.
    /// <para>
    /// <paramref name="resolvedConnection"/> is a provider's own resolved route. It receives the minted plan once the
    /// source is minted; while it is being minted (the provider resolves its route to answer), it receives a provisional
    /// plan with the same policy, derived from that connection and never cached.
    /// </para>
    /// </summary>
    public DataSourcePlan GetPlan(string name, string adapter, string? resolvedConnection = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(adapter);

        var key = new PlanKey(Normalize(name), Normalize(adapter));
        if (resolvedConnection is not null)
            return _plans.TryGet(key, out var minted)
                ? minted
                : CompilePlan(name, adapter, Identity(resolvedConnection), GetSource(name));
        TryMint(name, adapter, out var plan, out _);
        return plan;
    }

    /// <summary>
    /// Mints the plan for a source and adapter, or returns a provisional plan with the declared identity when the
    /// provider cannot resolve the source now. A provisional plan is not cached, so the next call resolves again.
    /// </summary>
    internal bool TryMint(string name, string adapter, out DataSourcePlan plan, out Exception? failure)
    {
        var key = new PlanKey(Normalize(name), Normalize(adapter));
        failure = null;
        if (Minting is { } active && active.Contains((this, key)))
        {
            // A provider that asks for its own plan while answering where its store is gets the declared plan.
            plan = DeclaredPlan(name, adapter);
            return false;
        }

        try
        {
            plan = _plans.Get(key, _ => Mint(name, adapter, key));
            return true;
        }
        catch (UnresolvedSourceException unresolved)
        {
            failure = unresolved.InnerException;
            plan = DeclaredPlan(name, adapter);
            return false;
        }
    }

    /// <summary>
    /// The plan derived from the source declaration alone: the identity Koan recorded before sources were minted from
    /// their physical store, <c>none</c> for a source without a generic connection string. Used to recognise a route
    /// record saved by an earlier version; never cached.
    /// </summary>
    internal DataSourcePlan DeclaredPlan(string name, string adapter)
    {
        var source = GetSource(name);
        return CompilePlan(name, adapter, Identity(source?.ConnectionString), source);
    }

    /// <summary>
    /// The plan for a literal connection a caller supplies (Direct <c>WithConnectionString</c>). It is compiled for the
    /// owning session and never admitted to the host cache, because literal values are unbounded input.
    /// </summary>
    internal DataSourcePlan LiteralPlan(string name, string adapter, string connection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(adapter);
        return CompilePlan(name, adapter, Identity(connection), GetSource(name));
    }

    private DataSourcePlan Mint(string name, string adapter, PlanKey key)
    {
        var source = GetSource(name);
        var minting = Minting ??= [];
        minting.Add((this, key));
        try
        {
            string? physical;
            try
            {
                physical = Volatile.Read(ref _physicalIdentity)?.Invoke(name, adapter);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                // The provider cannot resolve this source (a declared source without a connection, an unreachable
                // discovery). Opening the route reports that to the caller; the plan only needs its identity, so it
                // stays provisional and is resolved again on the next request.
                throw new UnresolvedSourceException(error);
            }

            var identity = string.IsNullOrWhiteSpace(physical) ? Identity(source?.ConnectionString) : physical;
            return CompilePlan(name, adapter, identity, source);
        }
        finally
        {
            minting.Remove((this, key));
        }
    }

    /// <summary>
    /// Get source definition by name (case-insensitive).
    /// </summary>
    /// <param name="name">Source name</param>
    /// <returns>Source definition or null if not found</returns>
    public SourceDefinition? GetSource(string name)
        => _sources.TryGetValue(name, out var source) ? source : null;

    /// <summary>
    /// Try to get source definition by name (case-insensitive).
    /// </summary>
    /// <param name="name">Source name</param>
    /// <param name="source">Source definition if found</param>
    /// <returns>True if source exists, false otherwise</returns>
    public bool TryGetSource(string name, out SourceDefinition source)
        => _sources.TryGetValue(name, out source!);

    /// <summary>
    /// Get all registered source names.
    /// </summary>
    public IReadOnlyCollection<string> GetSourceNames() => _sources.Keys.ToArray();

    /// <summary>
    /// Check if source exists (case-insensitive).
    /// </summary>
    public bool HasSource(string name) => _sources.ContainsKey(name);

    private static DataSourcePlan CompilePlan(
        string name,
        string adapter,
        string connectionIdentity,
        SourceDefinition? source)
    {
        var lifecycle = source?.StorageLifecycle ?? StorageLifecycle.Managed;
        var access = source?.Access ?? DataSourceAccess.ReadWrite;
        var settings = source?.Settings;
        var lanes = CompileReadLanes(name, adapter, source?.ReadLanes);
        var routeIdentity = Identity($"{Normalize(name)}|{Normalize(adapter)}|{connectionIdentity}");
        return new DataSourcePlan(
            name,
            adapter,
            lifecycle,
            access,
            routeIdentity,
            connectionIdentity,
            settings,
            lanes)
        {
            Layout = source?.Layout,
            EntityReadOnly = source?.ReadOnly
        };
    }

    private static T ReadPolicyValue<T>(IConfigurationSection source, string key, T fallback)
        where T : struct, Enum
    {
        var raw = source[key];
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        if (Enum.TryParse<T>(raw, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)) return parsed;

        throw new InvalidOperationException(
            $"Configuration '{source.Path}:{key}' has unsupported value '{raw}'. " +
            $"Use one of: {string.Join(", ", Enum.GetNames<T>())}.");
    }

    /// <summary>
    /// A source overlay that is absent unless configured (DATA-0183): null when blank, otherwise the same
    /// case-insensitive, defined-member rule and failure text as <see cref="ReadPolicyValue{T}"/>.
    /// </summary>
    private static T? ReadOptionalPolicyValue<T>(IConfigurationSection source, string key)
        where T : struct, Enum
    {
        var raw = source[key];
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (Enum.TryParse<T>(raw, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)) return parsed;

        throw new InvalidOperationException(
            $"Configuration '{source.Path}:{key}' has unsupported value '{raw}'. " +
            $"Use one of: {string.Join(", ", Enum.GetNames<T>())}.");
    }

    /// <summary>A boolean source overlay that is absent unless configured (DATA-0183): null when blank.</summary>
    private static bool? ReadOptionalBoolean(IConfigurationSection source, string key)
    {
        var raw = source[key];
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (bool.TryParse(raw, out var parsed)) return parsed;

        throw new InvalidOperationException(
            $"Configuration '{source.Path}:{key}' has unsupported value '{raw}'. " +
            $"Use one of: {bool.TrueString.ToLowerInvariant()}, {bool.FalseString.ToLowerInvariant()}.");
    }

    private static bool IsFrameworkSourceKey(string key) =>
        key.Equals(ConfigurationConstants.Sources.Adapter, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(ConfigurationConstants.Sources.Connection, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(ConfigurationConstants.Sources.StorageLifecycle, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(ConfigurationConstants.Sources.Access, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(ConfigurationConstants.Sources.ReadLanes, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(ConfigurationConstants.Sources.Layout, StringComparison.OrdinalIgnoreCase) ||
        key.Equals(ConfigurationConstants.Sources.ReadOnly, StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyDictionary<string, ReadLaneDefinition> ReadLanes(IConfigurationSection source)
    {
        var lanes = new Dictionary<string, ReadLaneDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var lane in source.GetSection(ConfigurationConstants.Sources.ReadLanes).GetChildren())
        {
            var settings = lane.GetChildren()
                .Where(child => !child.Key.Equals(
                    ConfigurationConstants.Sources.Connection,
                    StringComparison.OrdinalIgnoreCase))
                .ToDictionary(
                    child => child.Key,
                    child => child.Value ?? string.Empty,
                    StringComparer.OrdinalIgnoreCase);
            lanes.Add(lane.Key, new ReadLaneDefinition(
                lane.Key,
                lane[ConfigurationConstants.Sources.Connection] ?? string.Empty,
                settings));
        }

        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, ReadLaneDefinition>(lanes);
    }

    private static IReadOnlyDictionary<string, ReadLaneDefinition> FreezeReadLanes(
        IReadOnlyDictionary<string, ReadLaneDefinition>? lanes)
    {
        var copy = new Dictionary<string, ReadLaneDefinition>(StringComparer.OrdinalIgnoreCase);
        if (lanes is not null)
            foreach (var (name, lane) in lanes)
                copy.Add(name, lane with
                {
                    Settings = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
                        new Dictionary<string, string>(lane.Settings, StringComparer.OrdinalIgnoreCase))
                });
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, ReadLaneDefinition>(copy);
    }

    private static IReadOnlyDictionary<string, DataReadLanePlan> CompileReadLanes(
        string source,
        string adapter,
        IReadOnlyDictionary<string, ReadLaneDefinition>? lanes)
    {
        var plans = new Dictionary<string, DataReadLanePlan>(StringComparer.OrdinalIgnoreCase);
        if (lanes is not null)
            foreach (var (name, lane) in lanes)
            {
                var connectionIdentity = Identity(lane.ConnectionString);
                var routeIdentity = Identity(
                    $"{Normalize(source)}|{Normalize(adapter)}|READ|{Normalize(name)}|{connectionIdentity}");
                plans.Add(name, new DataReadLanePlan(
                    name,
                    routeIdentity,
                    connectionIdentity,
                    lane.Settings));
            }
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, DataReadLanePlan>(plans);
    }

    /// <summary>
    /// The one-way identity Koan derives from connection material: a SHA-256 hex digest, or <c>none</c> for a blank
    /// value. Adapters use it for <see cref="Abstractions.IRecordStoreFactory.ResolveStoreIdentity"/>, so store and
    /// plan connection identities are reduced the same way and neither retains the raw value.
    /// </summary>
    public static string IdentityOf(string? value) => Identity(value);

    private static string Identity(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "none";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    }

    private static string Normalize(string value) => value.Trim().ToUpperInvariant();

    private readonly record struct PlanKey(string Source, string Adapter);

    private sealed class UnresolvedSourceException(Exception inner)
        : Exception("The provider could not resolve the source's physical store.", inner);
}
