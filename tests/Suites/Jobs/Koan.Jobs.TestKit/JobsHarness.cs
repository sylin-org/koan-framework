using System.IO;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Jobs;
using Koan.Jobs.Testing;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Jobs.TestKit;

/// <summary>
/// One deterministic test harness for every tier. A real Koan app (AddKoan reflective discovery) with the data
/// adapter the consuming project references, a <see cref="FakeTimeProvider"/> as the clock, and the background
/// worker disabled so the test drives the orchestrator/scheduler explicitly. The same harness API powers the
/// shared <see cref="JobBehaviorSuite"/> on in-memory and on each durable adapter.
/// </summary>
public sealed class JobsHarness : IAsyncDisposable
{
    private readonly IntegrationHost _host;
    private readonly string? _dbPath;
    private readonly IDisposable? _lease;

    private JobsHarness(IntegrationHost host, FakeTimeProvider clock, string? dbPath, IDisposable? lease = null)
    {
        _host = host;
        _dbPath = dbPath;
        _lease = lease;
        Clock = clock;
        Driver = JobsTestDriver.From(host.Services);
        Coordinator = host.Services.GetRequiredService<IJobCoordinator>();
        Ledger = host.Services.GetRequiredService<IJobLedger>();
        Registry = host.Services.GetRequiredService<JobTypeRegistry>();
    }

    public FakeTimeProvider Clock { get; }
    public IServiceProvider Services => _host.Services;
    public JobsTestDriver Driver { get; }
    public IJobCoordinator Coordinator { get; }
    public IJobLedger Ledger { get; }
    internal JobTypeRegistry Registry { get; }

    /// <summary>In-memory tier — uses whatever (non-durable) data adapter the consuming project references.
    /// <paramref name="declare"/> runs inside <c>AddKoan(() =&gt; ...)</c>: the place for this host's schedules,
    /// observers and lifecycle declarations. <paramref name="configureServices"/> runs after composition.</summary>
    public static Task<JobsHarness> StartInMemory(Action<JobsOptions>? configure = null, Action<IServiceCollection>? configureServices = null, Action? declare = null)
        => StartCore(configure, null, null, configureServices: configureServices, declare: declare);

    /// <summary>SQLite durable tier — a temp-file database (the consuming project references the SQLite connector).</summary>
    public static Task<JobsHarness> StartSqlite(Action<JobsOptions>? configure = null, Action<IServiceCollection>? configureServices = null, Action? declare = null)
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-jobs-{Guid.NewGuid():n}.db");
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Default:ConnectionString"] = SqliteConnectionString(dbPath),
        };
        return StartCore(configure, settings, dbPath, configureServices: configureServices, declare: declare);
    }

    /// <summary>Generic durable tier — caller supplies the data-source settings (Mongo/Postgres/SqlServer).</summary>
    public static Task<JobsHarness> StartWithSettings(IReadOnlyDictionary<string, string?> settings, Action<JobsOptions>? configure = null, Action<IServiceCollection>? configureServices = null, bool clearOnStart = true, Action? declare = null)
        => StartCore(configure, settings, null, clearOnStart, configureServices, declare);

    /// <summary>SQLite against a specific db file (for crash/restart tests). <paramref name="clearOnStart"/> false =
    /// reuse the existing data (a "reboot"); <paramref name="ownsDb"/> false = leave the file for the test to manage.</summary>
    public static Task<JobsHarness> StartSqliteAt(string dbPath, bool clearOnStart, bool ownsDb, Action<JobsOptions>? configure = null, Action<IServiceCollection>? configureServices = null, Action? declare = null)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
            ["Koan:Data:Sources:Default:ConnectionString"] = SqliteConnectionString(dbPath),
        };
        return StartCore(configure, settings, ownsDb ? dbPath : null, clearOnStart, configureServices, declare);
    }

    private static async Task<JobsHarness> StartCore(Action<JobsOptions>? configure, IReadOnlyDictionary<string, string?>? settings, string? dbPath, bool clearOnStart = true, Action<IServiceCollection>? configureServices = null, Action? declare = null)
    {
        // Mongo's TTL monitor uses wall time. Start ahead of it so terminal records survive until
        // the test explicitly drives archival; an old fixed date races the server's background expiry.
        var clock = new FakeTimeProvider(new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1), TimeSpan.Zero));
        var builder = KoanIntegrationHost.Configure();
        if (settings is not null) builder = builder.WithSettings(settings);
        var host = builder
            .ConfigureServices(s =>
            {
                s.AddSingleton<TimeProvider>(clock);
                if (declare is null) s.AddKoan();
                else s.AddKoan(declare);   // declarations belong to this host only while it composes
                s.Configure<JobsOptions>(o =>
                {
                    o.EnableWorker = false;
                    o.RescheduleJitter = TimeSpan.Zero;
                    configure?.Invoke(o);
                });
                configureServices?.Invoke(s);
            })
            .Build();
        await host.Start();
        if (clearOnStart)
        {
            await EnsureJobSchema();   // framework-defined entities need their tables ensured on some adapters
            await ClearLedgerRows();
        }
        return new JobsHarness(host, clock, dbPath);
    }

    /// <summary>
    /// Lends this host to the calling test, with the ledger's rows cleared: one host serves every spec of its shape, and
    /// the specs stay apart by data. The lease binds the host to the test's flow and releases it on dispose; the host
    /// lives on with its owner. Specs that lease one host run one at a time (a class's specs do), since a drain runs
    /// whatever the ledger holds.
    /// </summary>
    public async Task<JobsHarness> Lease()
    {
        if (_lease is not null) throw new InvalidOperationException("A lease cannot be lent again; lease the owning harness.");
        var binding = Koan.Core.Hosting.App.AppHost.Bind(_host.Services);
        try
        {
            await ClearLedgerRows();
            return new JobsHarness(_host, Clock, dbPath: null, binding);
        }
        catch
        {
            binding.Dispose();
            throw;
        }
    }

    /// <summary>Removes every ledger, gate and metric row, keeping the host: a spec class that shares one harness
    /// across its tests resets the rows, not the host.</summary>
    public Task ClearLedger() => ClearLedgerRows();

    private static async Task ClearLedgerRows()
    {
        // Use RemoveStrategy.Safe (DeleteMany), NOT the default Optimized — on Mongo, Optimized resolves to Fast =
        // drop-and-recreate the collection, and repeating that DDL across rapid cycles on one server churns the
        // catalog/index builds and flakes intermittently. A document delete has no DDL and is reliable on every tier.
        await JobRecord.RemoveAll(RemoveStrategy.Safe);
        await JobGateRecord.RemoveAll(RemoveStrategy.Safe);
        await JobMetric.RemoveAll(RemoveStrategy.Safe);
    }

    private static string SqliteConnectionString(string dbPath)
        => $"Data Source={dbPath};Pooling=False";

    private static async Task EnsureJobSchema()
    {
        var ensure = new Instruction(DataInstructions.EnsureCreated);
        try { await Data<JobRecord, string>.Execute<object?>(ensure); } catch { /* no-op on adapters without schema */ }
        try { await Data<JobGateRecord, string>.Execute<object?>(ensure); } catch { }
        try { await Data<JobMetric, string>.Execute<object?>(ensure); } catch { }
    }

    /// <summary>In-process stage-handler executor. Runs exactly one stage per call through the real orchestration path.</summary>
    public JobStagePilot Pilot => new(this);

    public void Advance(TimeSpan by) => Clock.Advance(by);
    public Task Drain(CancellationToken ct = default) => Driver.Drain(ct);
    public Task TriggerDue(CancellationToken ct = default) => Driver.TriggerDue(ct);
    public Task Boot(CancellationToken ct = default) => Driver.SubmitBoot(ct);
    public Task Reap(CancellationToken ct = default) => Driver.Reap(ct);
    public Task<int> Archive(CancellationToken ct = default) => Driver.Archive(ct);
    public Task FlushMetrics(CancellationToken ct = default) => Driver.FlushMetrics(ct);

    public Task<JobStatus?> StatusOf<T>(string workId) where T : Entity, IKoanJob<T>
        => Coordinator.Status(typeof(T).FullName!, workId, default);

    public async Task<JobRecord?> JobFor<T>(string workId) where T : Entity, IKoanJob<T>
    {
        var jobs = await Ledger.Query(new JobQuery(WorkType: typeof(T).FullName!, WorkId: workId), default);
        return jobs.OrderByDescending(j => j.FirstSubmittedAt).FirstOrDefault();
    }

    public async ValueTask DisposeAsync()
    {
        if (_lease is not null)
        {
            _lease.Dispose();
            return;
        }
        await _host.DisposeAsync();
        if (_dbPath is not null && File.Exists(_dbPath)) File.Delete(_dbPath);
    }
}
