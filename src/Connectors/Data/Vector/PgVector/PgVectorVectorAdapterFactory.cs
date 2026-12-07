using System.Net.Sockets;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Koan.Core.Services;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Npgsql;
using Koan.Data.Relational.Npgsql.Runtime;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Koan.Data.Vector.Connector.PgVector;

/// <summary>Creates immutable-plan-bound pgvector stores and declares pgvector source nodes.</summary>
[ProviderPriority(Infrastructure.Constants.Provider.Priority)]
[KoanService(ServiceKind.Vector, shortCode: Infrastructure.Constants.Provider.Name, name: "PostgreSQL + pgvector",
    ContainerImage = "pgvector/pgvector", DefaultTag = "pg16", DefaultPorts = [5432],
    Capabilities = ["protocol=postgres", "vector-search=true", "filters=true", "session-visibility=true"],
    Env = ["POSTGRES_USER=postgres", "POSTGRES_PASSWORD", "POSTGRES_DB=Koan"],
    Volumes = ["./Data/pgvector-pg16:/var/lib/postgresql/data"],
    AppEnv = ["Koan__Data__PgVector__ConnectionString={scheme}://{host}:{port}"],
    Scheme = "postgres", Host = Infrastructure.Constants.Provider.Name, EndpointPort = 5432,
    UriPattern = "postgres://{host}:{port}", LocalScheme = "postgres", LocalHost = "localhost",
    LocalPort = 5432, LocalPattern = "postgres://{host}:{port}")]
public sealed class PgVectorVectorAdapterFactory : IVectorStoreFactory, IDataSourceNodeFactory
{
    private const string MaintenanceDatabase = "postgres";

    private static readonly (string NativeCode, FailureMeaning Meaning)[] FailureEntries =
    [
        (PostgresErrorCodes.UniqueViolation, new(AdapterFailureKind.Conflict, DataFailureKind.UniqueConflict)),
        (PostgresErrorCodes.SerializationFailure, AdapterFailureKind.Transient),
        (PostgresErrorCodes.DeadlockDetected, AdapterFailureKind.Transient),
        (PostgresErrorCodes.LockNotAvailable, AdapterFailureKind.Transient),
        ("28000", AdapterFailureKind.Unauthenticated),
        ("28P01", AdapterFailureKind.Unauthenticated),
        ("3D000", AdapterFailureKind.NotFound),
        ("58P01", AdapterFailureKind.NotFound),
        ("0A000", AdapterFailureKind.NotFound),
        ("42501", AdapterFailureKind.Forbidden),
        ("08000", AdapterFailureKind.Unreachable),
        ("08001", AdapterFailureKind.Unreachable),
        ("08003", AdapterFailureKind.Unreachable),
        ("08004", AdapterFailureKind.Unreachable),
        ("08006", AdapterFailureKind.Unreachable),
        ("08007", AdapterFailureKind.Unreachable),
        ("08P01", AdapterFailureKind.Unreachable),
        ("57P01", AdapterFailureKind.Unreachable),
        ("57P02", AdapterFailureKind.Unreachable),
        ("57P03", AdapterFailureKind.Unreachable)
    ];

    internal static readonly FailureMap Failures = new FailureMap(FailureEntries)
        .For<PostgresException>(
            static ex => string.IsNullOrEmpty(ex.SqlState) ? [] : [ex.SqlState],
            FailureEntries)
        .For<NpgsqlException>(
            static ex => ex is PostgresException ? [] : ex.InnerException is TimeoutException ? ["timeout"] : ["unreachable"],
            ("timeout", AdapterFailureKind.Timeout),
            ("unreachable", AdapterFailureKind.Unreachable))
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.NotFound));

    private readonly IConfiguration _configuration;
    private readonly DataSourceRegistry _sources;
    private readonly PgVectorOptions _options;

    public PgVectorVectorAdapterFactory(
        IConfiguration configuration,
        DataSourceRegistry sources,
        IOptions<PgVectorOptions> options)
    {
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));
        _sources = sources ?? throw new ArgumentNullException(nameof(sources));
        ArgumentNullException.ThrowIfNull(options);
        _options = Validate(options.Value);

        StoreProfile = new StoreProfile(
            singleWriterProcess: false,
            memoryResident: false,
            maxMetadataBytes: _options.MaxMetadataBytesPerPoint,
            failures: Failures);
        VectorProfile = new VectorProfile(
            maxBatchPoints: _options.MaxBatchPoints,
            maxSearchCandidates: _options.MaxSearchCandidates,
            idForm: StorageIdForm.Any,
            indexedValueForm: IndexedValueForm.Native,
            batchAtomic: false,
            accuracy: VectorSearchAccuracy.Exact,
            reportsWriteOutcomes: true);
    }

    public string Provider => Infrastructure.Constants.Provider.Name;
    public IReadOnlyCollection<string> Aliases => Infrastructure.Constants.Provider.Aliases;
    public NameGrammar Names { get; } = new() { MaxBytes = 63 };
    public StoreProfile StoreProfile { get; }
    public VectorProfile VectorProfile { get; }

    public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
    {
        Style = StorageNamingStyle.EntityType,
        Separator = "_",
        NameOverride = entity => StorageNameGenerator.Anchor(entity, StorageNamingStyle.EntityType, "_", NameCasing.AsIs) + "_vector",
        PartitionSeparator = '#',
        Partition = new PartitionTokenPolicy { GuidFormat = "N", Lowercase = false },
    };

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var (connectionString, isAuto, searchPath, error) = ResolveRoute(plan.Source);
        if (error is not null)
        {
            return new DataSourceNodeDescriptor
            {
                Route = null,
                Owner = null,
                Profile = new AdapterProfile
                {
                    Names = Names,
                    Timeout = TimeSpan.FromSeconds(5)
                },
                Lifecycle = new DataLifecycleSteps(
                    Validate: (_, _) => ValueTask.FromResult(DataTargetValidation.Invalid(
                        AdapterReason.Misconfigured,
                        Redactor.DeIdentify(error.Message),
                        "Configure a valid PostgreSQL connection string or postgres:// URI.",
                        untilChanged: true,
                        error: () => error)))
            };
        }

        var password = isAuto ? null : NpgsqlConnector.ExtractPassword(connectionString);
        var credential = password is not null
            ? CredentialResolver.Optional.FromOptions(
                $"{Infrastructure.Constants.Configuration.Section}:Password",
                password)
            : CredentialResolver.NoneExpected;
        var displayRoute = isAuto ? Infrastructure.Constants.Configuration.Automatic : NpgsqlConnector.DisplayRoute(connectionString);
        var connector = services.GetRequiredService<NpgsqlConnector>();
        var consent = ParseConsent(plan.Settings, "AllowProductionProvisioning")
            || ParseConsent(plan.Settings, "AllowProductionDdl");

        string ActiveConnection(AdapterNode node) =>
            isAuto ? node.Route ?? connectionString : connectionString;

        return new DataSourceNodeDescriptor
        {
            Route = displayRoute,
            DiscoveryService = isAuto ? Provider : null,
            Owner = new PgVectorSourceProbe(isAuto ? null : connectionString, isAuto ? null : displayRoute),
            Profile = new AdapterProfile
            {
                Names = Names,
                Timeout = TimeSpan.FromSeconds(5),
                Credential = credential
            },
            ProvisionConsent = consent,
            Lifecycle = new DataLifecycleSteps(
                Validate: async (node, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    var active = ActiveConnection(node);
                    if (IsAuto(active))
                    {
                        return DataTargetValidation.Invalid(
                            AdapterReason.NotConfigured,
                            $"PgVector source '{plan.Source}' did not resolve a PostgreSQL connection string.",
                            "Configure Koan:Data:PgVector:ConnectionString, a paired PostgreSQL source, or start discovery.");
                    }

                    NpgsqlConnectionStringBuilder builder;
                    try
                    {
                        builder = NpgsqlConnector.Build(active);
                        if (string.IsNullOrWhiteSpace(builder.Host))
                            throw new ArgumentException("A PostgreSQL host is required.");
                    }
                    catch (Exception ex) when (ex is ArgumentException or FormatException or UriFormatException)
                    {
                        return DataTargetValidation.Invalid(
                            AdapterReason.Misconfigured,
                            Redactor.DeIdentify(ex.Message),
                            "Configure a valid PostgreSQL connection string.",
                            untilChanged: true,
                            error: () => ex);
                    }

                    try
                    {
                        if (await NpgsqlDialectHelper.DatabaseExists(active, MaintenanceDatabase, ct).ConfigureAwait(false))
                            return DataTargetValidation.Present;

                        var dbName = builder.Database;
                        return DataTargetValidation.Missing(
                            $"PostgreSQL database '{dbName}' does not exist.",
                            $"Provision or create PostgreSQL database '{dbName}' for source '{plan.Source}'.",
                            whenUncreatable: () => new InvalidOperationException(
                                $"{plan.StorageLifecycle}/{plan.Access} PgVector source '{plan.Source}' requires existing database '{dbName}'."));
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        var reason = AdapterReason.Unreachable;
                        var meaning = Failures.Classify(ex, out _);
                        if (meaning.Kind != AdapterFailureKind.Unknown)
                            reason = AdapterReason.From(meaning.Kind);
                        return DataTargetValidation.Invalid(
                            reason,
                            Redactor.DeIdentify(ex.Message),
                            $"Ensure PostgreSQL with pgvector at '{NpgsqlConnector.DisplayRoute(active)}' is reachable.",
                            untilChanged: reason is AdapterReason.Misconfigured or AdapterReason.Unauthenticated);
                    }
                },
                Provision: async (node, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    var active = ActiveConnection(node);
                    await NpgsqlDialectHelper.CreateDatabase(active, MaintenanceDatabase, ct).ConfigureAwait(false);
                    return StepVerdict.Fine;
                },
                Verify: async (node, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    var active = ActiveConnection(node);
                    var targetRoute = new RelationalRoute(
                        plan.Source,
                        active,
                        NpgsqlConnector.ResolveUnitKey(active, searchPath),
                        plan.Access,
                        plan.StorageLifecycle);
                    await using var conn = await connector.Open(targetRoute, ConnectionUse.ReadOnly, ct)
                        .ConfigureAwait(false);
                    await using var command = conn.CreateCommand();
                    command.CommandText = "SELECT 1";
                    _ = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
                    return StepVerdict.Fine;
                })
        };
    }

    public IVectorStore<TKey> CreateStore<TEntity, TKey>(
        IServiceProvider services,
        IDataStoreBinding binding,
        VectorSpacePlan plan)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);

        var connector = services.GetRequiredService<NpgsqlConnector>();
        return new PgVectorStore<TKey>(
            connector,
            () => ResolveRelationalRoute(binding, plan.Source),
            _options);
    }

    private RelationalRoute ResolveRelationalRoute(IDataStoreBinding? binding, string source)
    {
        var (connection, isAuto, searchPath, error) = ResolveRoute(source);
        if (error is not null) throw error;

        if (isAuto && binding?.SourceNode.Route is { Length: > 0 } nodeRoute && !IsAuto(nodeRoute))
            connection = nodeRoute;

        if (IsAuto(connection))
        {
            throw new InvalidOperationException(
                $"PgVector source '{source}' has no concrete PostgreSQL placement. Configure its ConnectionString or a paired PostgreSQL source.");
        }

        var plan = binding?.Plan ?? _sources.GetPlan(source, Provider, connection);
        return new RelationalRoute(
            plan.Source,
            connection,
            NpgsqlConnector.ResolveUnitKey(connection, searchPath),
            plan.Access,
            plan.StorageLifecycle);
    }

    private (string ConnectionString, bool IsAuto, string? SearchPath, InvalidOperationException? Error) ResolveRoute(string source)
    {
        var name = string.IsNullOrWhiteSpace(source) ? "Default" : source;
        string connection;
        var paired = false;
        if (IsPairedSource(_sources.GetSource(name)?.Adapter))
        {
            connection = ResolvePaired(name);
            paired = true;
        }
        else
        {
            connection = AdapterConnectionResolver.ResolveRoutedConnection(
                _configuration, _sources, Provider, name, _options.ConnectionString, this);
            if (IsAuto(connection))
            {
                connection = ResolvePaired(name);
                paired = true;
            }
        }

        if (IsAuto(connection))
            return (Infrastructure.Constants.Configuration.Automatic, true, null, null);

        try
        {
            var builder = NpgsqlConnector.Build(connection);
            if (paired)
            {
                if (string.IsNullOrWhiteSpace(builder.Database))
                    builder.Database = FirstConcrete(_configuration[Infrastructure.Constants.Configuration.PairedDatabase], "Koan")!;
                if (string.IsNullOrWhiteSpace(builder.Username))
                    builder.Username = FirstConcrete(_configuration[Infrastructure.Constants.Configuration.PairedUsername], "postgres")!;
                if (string.IsNullOrWhiteSpace(builder.Password))
                    builder.Password = FirstConcrete(_configuration[Infrastructure.Constants.Configuration.PairedPassword], "postgres")!;
                if (string.IsNullOrWhiteSpace(builder.SearchPath))
                    builder.SearchPath = FirstConcrete(_configuration[Infrastructure.Constants.Configuration.PairedSearchPath]);
            }

            if (string.IsNullOrWhiteSpace(builder.Host))
                throw new InvalidOperationException("a PostgreSQL host is required");

            var searchPath = string.IsNullOrWhiteSpace(builder.SearchPath) ? null : builder.SearchPath;
            return (builder.ConnectionString, false, searchPath, null);
        }
        catch (Exception ex) when (ex is ArgumentException or UriFormatException or KeyNotFoundException or FormatException or InvalidCastException or InvalidOperationException)
        {
            return (string.Empty, false, null, new InvalidOperationException(
                "PgVector requires a PostgreSQL connection string or postgres:// URI.", ex));
        }
    }

    private string ResolvePaired(string source)
    {
        var pairedDefault = FirstConcrete(
            _configuration[Infrastructure.Constants.Configuration.PairedConnectionString],
            _configuration.GetConnectionString("Postgres"),
            _options.ConnectionString) ?? Infrastructure.Constants.Configuration.Automatic;
        return AdapterConnectionResolver.ResolveRoutedConnection(
            _configuration,
            _sources,
            Infrastructure.Constants.Provider.PairedDataProvider,
            source,
            pairedDefault,
            this);
    }

    private static bool IsPairedSource(string? adapter) =>
        adapter is not null &&
        (adapter.Equals("postgres", StringComparison.OrdinalIgnoreCase) ||
         adapter.Equals("postgresql", StringComparison.OrdinalIgnoreCase) ||
         adapter.Equals("npgsql", StringComparison.OrdinalIgnoreCase));

    private static string? FirstConcrete(params string?[] values) =>
        values.FirstOrDefault(static value => !IsAuto(value));

    private static bool IsAuto(string? value) =>
        string.IsNullOrWhiteSpace(value) ||
        string.Equals(value.Trim(), Infrastructure.Constants.Configuration.Automatic, StringComparison.OrdinalIgnoreCase);

    private static bool ParseConsent(IReadOnlyDictionary<string, string> settings, string key) =>
        settings.TryGetValue(key, out var raw) && bool.TryParse(raw, out var allowed) && allowed;

    private static PgVectorOptions Validate(PgVectorOptions value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.CommandTimeoutSeconds <= 0) throw Invalid(nameof(value.CommandTimeoutSeconds));
        if (value.MaxMetadataBytesPerPoint <= 0) throw Invalid(nameof(value.MaxMetadataBytesPerPoint));
        if (value.MaxBatchPoints <= 0) throw Invalid(nameof(value.MaxBatchPoints));
        if (value.MaxSearchCandidates <= 0) throw Invalid(nameof(value.MaxSearchCandidates));
        return value;
    }

    private static InvalidOperationException Invalid(string name) =>
        new($"PgVectorOptions.{name} must be greater than zero.");
}

internal sealed class PgVectorSourceProbe(
    string? configuredConnectionString = null,
    string? displayRoute = null) : IAdapterProbe
{
    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        var effective = configuredConnectionString is not null &&
                        displayRoute is not null &&
                        string.Equals(route, displayRoute, StringComparison.Ordinal)
            ? configuredConnectionString
            : route;
        return ProbeRoute(effective, ct);
    }

    internal static async ValueTask<ProbeResult> ProbeRoute(string route, CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                "PgVector probe did not answer in the time given.",
                "Ensure PostgreSQL with pgvector is running and reachable.");
        }

        if (string.IsNullOrWhiteSpace(route) ||
            string.Equals(route.Trim(), Infrastructure.Constants.Configuration.Automatic, StringComparison.OrdinalIgnoreCase))
        {
            return ProbeResult.Failed(
                AdapterReason.MissingDependency,
                "PgVector connection is set to 'auto' and no backing PostgreSQL instance was discovered.",
                "Configure Koan:Data:PgVector:ConnectionString, a paired PostgreSQL source, or start PostgreSQL discovery.");
        }

        string maintenanceCs;
        try
        {
            var builder = NpgsqlConnector.Build(route);
            if (string.IsNullOrWhiteSpace(builder.Host))
                throw new ArgumentException("A PostgreSQL host is required.");
            maintenanceCs = NpgsqlConnector.MaintenanceConnectionString(route, "postgres");
        }
        catch (OperationCanceledException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                "PgVector probe did not answer in the time given.",
                "Ensure PostgreSQL with pgvector is running and reachable.");
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or UriFormatException)
        {
            return ProbeResult.Failed(
                AdapterReason.Misconfigured,
                $"Route configuration for 'pgvector' is invalid: {Redactor.DeIdentify(ex.Message)}",
                "Correct the PgVector PostgreSQL connection string configuration.");
        }

        try
        {
            await using var connection = new NpgsqlConnection(maintenanceCs);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = new NpgsqlCommand(
                "SELECT EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'vector')",
                connection);
            return Convert.ToBoolean(await command.ExecuteScalarAsync(ct).ConfigureAwait(false))
                ? ProbeResult.Reached("PostgreSQL answered and offers the vector extension.")
                : ProbeResult.Failed(
                    AdapterReason.MissingDependency,
                    "PostgreSQL answered, but the vector extension is not available.",
                    "Install pgvector on this server (for example the pgvector/pgvector image), or point this route at one that has it.");
        }
        catch (OperationCanceledException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                "PgVector probe did not answer in the time given.",
                "Ensure PostgreSQL with pgvector is running and reachable.");
        }
        catch (TimeoutException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                "PgVector probe timed out.",
                "Ensure PostgreSQL with pgvector is running and reachable.");
        }
        catch (Exception ex)
        {
            var reason = AdapterReason.Unreachable;
            var meaning = PgVectorVectorAdapterFactory.Failures.Classify(ex, out _);
            if (meaning.Kind != AdapterFailureKind.Unknown)
                reason = AdapterReason.From(meaning.Kind);
            if (reason == AdapterReason.MissingDependency)
                reason = AdapterReason.Unreachable;

            var detail = ex is SocketException or NpgsqlException { InnerException: SocketException }
                ? "PgVector PostgreSQL server did not answer."
                : $"{ex.GetType().Name}: {Redactor.DeIdentify(ex.Message)}";
            var correction = reason switch
            {
                AdapterReason.Unauthenticated => "Check the configured credentials for PgVector.",
                AdapterReason.Misconfigured => "Correct the PgVector PostgreSQL connection string configuration.",
                _ => "Ensure PostgreSQL with pgvector is running and reachable."
            };
            return ProbeResult.Failed(reason, detail, correction);
        }
    }
}
