using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Testing.Integration;

/// <summary>
/// Canonical entry point for Koan integration tests, per ARCH-0079. Builds a real
/// <see cref="IHost"/> with config seeded from a dictionary, lets the test supply additional
/// service registrations (typically <c>services.AddKoan()</c>), and produces an
/// <c>await using</c>-disposable host.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why not call <c>AddKoan()</c> inside the helper?</b> Different tests need different
/// bootstrap shapes — full <c>AddKoan()</c>, partial <c>AddKoanCore()</c>, mock-injecting
/// variants. Keeping the helper bootstrap-agnostic lets it serve every Koan integration
/// suite without becoming opinionated about which assemblies must be referenced.
/// </para>
/// <para>
/// <b>Cross-suite reuse:</b> replaces the per-suite ad-hoc <c>RedisCacheNode</c>-style
/// helpers introduced during the cache pillar's M4 cornerstone work. Adapter integration
/// suites adopt this helper directly; the canon (ARCH-0079) mandates new adapters use it
/// instead of inventing their own host wiring.
/// </para>
/// <para>
/// <b>Project placement (ARCH-0091):</b> this type lives in the xUnit-agnostic
/// <c>Koan.Testing.Hosting</c> project (no xUnit dependency) so it can be referenced by both
/// xUnit v2 and v3 consumers across the test-suite's framework migration.
/// </para>
/// </remarks>
public static class KoanIntegrationHost
{
    /// <summary>Start a fluent configuration chain for a new integration host.</summary>
    public static Builder Configure() => new();

    public sealed class Builder
    {
        // A test host is hermetic: it does not discover services on the machine it runs on unless a spec opts in
        // (WithSettings([KoanTestDiscovery.Enabled])), it holds its periodic workers unless a spec opts in
        // (WithWorkers()), and it elects a memory-resident store when the suite references one, unless the spec names a
        // store (KoanTestStores).
        private readonly Dictionary<string, string?> _settings = new(StringComparer.Ordinal)
        {
            [KoanTestDiscovery.Key] = KoanTestDiscovery.Off,
            [KoanTestWorkers.Key] = KoanTestWorkers.Off,
            [KoanTestStores.ResidencyKey] = KoanTestStores.Memory,
        };
        private string? _contentRoot;
        private Action<IServiceCollection>? _configureServices;
        private Action<IConfigurationBuilder>? _configureAppConfiguration;
        // A test host must never run as Production: the bare generic-host default ("Production") trips the
        // relational DDL guard (DDL-not-allowed-in-production), so durable adapters (Postgres/SqlServer) never
        // auto-create their tables. "Test" is the neutral choice — non-production (DDL allowed) but not
        // "Development" (which would arm self-orchestration heuristics). Override via WithEnvironment.
        private string _environment = "Test";

        /// <summary>Set a single configuration key/value pair (merged into in-memory config).</summary>
        public Builder WithSetting(string key, string? value)
        {
            if (string.IsNullOrEmpty(key)) throw new ArgumentException("Configuration key cannot be empty.", nameof(key));
            _settings[key] = value;
            return this;
        }

        /// <summary>
        /// Run the host's periodic workers (the job worker, outbox sweeper, TTL purge, embedding worker, ...), which a test
        /// host holds by default: for a spec that waits on a worker rather than driving the work itself.
        /// </summary>
        public Builder WithWorkers() => WithSetting(KoanTestWorkers.Key, KoanTestWorkers.Enabled.Value);

        /// <summary>Override the host environment name (default "Test"). A non-production environment is
        /// required for relational adapters to auto-create schema in integration tests.</summary>
        public Builder WithEnvironment(string environment)
        {
            if (string.IsNullOrWhiteSpace(environment)) throw new ArgumentException("Environment cannot be empty.", nameof(environment));
            _environment = environment;
            return this;
        }

        /// <summary>
        /// Run the host in <paramref name="contentRoot"/> instead of its own temporary directory: for a spec that needs a
        /// real application's files. The host never deletes a directory it did not create.
        /// </summary>
        public Builder WithContentRoot(string contentRoot)
        {
            if (string.IsNullOrWhiteSpace(contentRoot)) throw new ArgumentException("Content root cannot be empty.", nameof(contentRoot));
            _contentRoot = Path.GetFullPath(contentRoot);
            return this;
        }

        /// <summary>Merge a dictionary of configuration key/value pairs into in-memory config.</summary>
        public Builder WithSettings(IEnumerable<KeyValuePair<string, string?>> settings)
        {
            if (settings is null) throw new ArgumentNullException(nameof(settings));
            foreach (var kvp in settings)
            {
                _settings[kvp.Key] = kvp.Value;
            }
            return this;
        }

        /// <summary>
        /// Extend the configuration pipeline with additional sources (env vars, JSON files, etc.).
        /// Runs after the in-memory <see cref="WithSetting"/> seed so later sources can override.
        /// </summary>
        public Builder ConfigureAppConfiguration(Action<IConfigurationBuilder> configure)
        {
            if (configure is null) throw new ArgumentNullException(nameof(configure));
            _configureAppConfiguration += configure;
            return this;
        }

        /// <summary>
        /// Register services. Typically called as
        /// <c>.ConfigureServices(s => s.AddKoan())</c> to trigger full reflective discovery,
        /// or with additional manual registrations for tests that need to inject mocks.
        /// </summary>
        public Builder ConfigureServices(Action<IServiceCollection> configure)
        {
            if (configure is null) throw new ArgumentNullException(nameof(configure));
            _configureServices += configure;
            return this;
        }

        /// <summary>
        /// Build the host without starting hosted services. Use when the test needs to
        /// inspect or manipulate the service provider before lifecycle start.
        /// </summary>
        /// <remarks>
        /// Each host runs in a content root of its own, a new temporary directory deleted when the host is disposed, so a
        /// file the host writes under its content root (a SQLite file, the data route state) belongs to that host alone.
        /// </remarks>
        public IntegrationHost Build()
        {
            var owned = _contentRoot is null ? IntegrationHost.CreateContentRoot() : null;
            try
            {
                var host = new HostBuilder()
                    .UseEnvironment(_environment)
                    .UseContentRoot(_contentRoot ?? owned!)
                    // The same container in every environment. A generic host named Development would otherwise
                    // construct every service at build, and a web graph (MVC) cannot be constructed without a web host.
                    .UseDefaultServiceProvider(options =>
                    {
                        options.ValidateOnBuild = false;
                        options.ValidateScopes = false;
                    })
                    .ConfigureAppConfiguration(cfg =>
                    {
                        if (_settings.Count > 0) cfg.AddInMemoryCollection(_settings);
                        _configureAppConfiguration?.Invoke(cfg);
                    })
                    .ConfigureServices(services => _configureServices?.Invoke(services))
                    .Build();

                return new IntegrationHost(host, owned);
            }
            catch
            {
                if (owned is not null) IntegrationHost.DeleteContentRoot(owned);
                throw;
            }
        }

        /// <summary>
        /// Build the host AND start hosted services. The returned <see cref="IntegrationHost"/>
        /// is ready to use; dispose via <c>await using</c> or call
        /// <see cref="IntegrationHost.Stop"/> explicitly.
        /// </summary>
        public async Task<IntegrationHost> Start(CancellationToken ct = default)
        {
            var host = Build();
            try
            {
                await host.Start(ct).ConfigureAwait(false);
                return host;
            }
            catch (Exception startFailure)
            {
                try
                {
                    await host.DisposeAfterFailedStart().ConfigureAwait(false);
                }
                catch (Exception cleanupFailure)
                {
                    throw new AggregateException(
                        "Integration host startup and cleanup both failed.",
                        startFailure,
                        cleanupFailure);
                }

                throw;
            }
        }
    }
}

/// <summary>
/// Test-friendly handle over an <see cref="IHost"/>. Implements <see cref="IAsyncDisposable"/>
/// so test code can use <c>await using</c> — <see cref="IHost"/> itself only declares
/// <see cref="IDisposable"/>, which would prevent async disposal at the interface level.
/// </summary>
public sealed class IntegrationHost : IAsyncDisposable
{
    private readonly IHost _host;
    private readonly string? _ownedContentRoot;
    private bool _disposed;

    internal IntegrationHost(IHost host, string? ownedContentRoot = null)
    {
        _host = host;
        _ownedContentRoot = ownedContentRoot;
    }

    /// <summary>The DI container produced by the host.</summary>
    public IServiceProvider Services => _host.Services;

    /// <summary>The underlying <see cref="IHost"/> for tests that need direct lifecycle control.</summary>
    public IHost Host => _host;

    /// <summary>
    /// Selects this host for the calling flow until disposed. A host is already bound to the flow that built it (the
    /// test's, T4); enter it explicitly from a flow that did not build it (a shared fixture's host) or to mean one of
    /// several overlapping hosts.
    /// </summary>
    public IDisposable Enter() => AppHost.PushScope(Services);

    /// <summary>Start the host's hosted services. Most tests should use <c>Start</c> on the builder instead.</summary>
    public Task Start(CancellationToken ct = default) => _host.StartAsync(ct);

    /// <summary>Stop the host's hosted services gracefully.</summary>
    public Task Stop(CancellationToken ct = default) => _host.StopAsync(ct);

    internal ValueTask DisposeAfterFailedStart() => DisposeCore(stopHost: false);

    public ValueTask DisposeAsync() => DisposeCore(stopHost: true);

    internal static string CreateContentRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), "koan-test-hosts", Guid.CreateVersion7().ToString("n"));
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.CreateDirectory(path);
                return path;
            }
            // The last host out of the shared parent removes it (RemoveEmptyParent); creating a child in that instant retries.
            catch (DirectoryNotFoundException) when (attempt < 5) { }
        }
    }

    /// <summary>
    /// Best effort: a store may still hold a file for a moment after disposal (a pooled SQLite connection), and a test
    /// must not fail on cleanup. What cannot be deleted stays under the temporary directory.
    /// </summary>
    internal static void DeleteContentRoot(string path)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                RemoveEmptyParent(path);
                return;
            }
            catch (IOException) { Thread.Sleep(50 * (attempt + 1)); }
            catch (UnauthorizedAccessException) { Thread.Sleep(50 * (attempt + 1)); }
        }
    }

    // The last host to leave removes the shared parent; one that other hosts still use is not empty and stays.
    private static void RemoveEmptyParent(string path)
    {
        try
        {
            var parent = Path.GetDirectoryName(path);
            if (parent is not null && Directory.Exists(parent)) Directory.Delete(parent, recursive: false);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async ValueTask DisposeCore(bool stopHost)
    {
        if (_disposed) return;
        _disposed = true;
        Exception? stopFailure = null;
        if (stopHost)
        {
            try
            {
                await _host.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                stopFailure = exception;
            }
        }

        try
        {
            if (_host is IAsyncDisposable asyncHost)
            {
                await asyncHost.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                _host.Dispose();
            }
        }
        catch (Exception disposeFailure) when (stopFailure is not null)
        {
            throw new AggregateException("Integration host stop and disposal both failed.", stopFailure, disposeFailure);
        }
        finally
        {
            if (_ownedContentRoot is not null) DeleteContentRoot(_ownedContentRoot);
        }

        if (stopFailure is not null) ExceptionDispatchInfo.Capture(stopFailure).Throw();
    }
}
