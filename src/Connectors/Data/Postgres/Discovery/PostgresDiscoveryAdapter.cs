using System.Net;
using System.Reflection;
using Koan.Core;
using Koan.Core.Services;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Routes;
using Koan.Data.Connector.Postgres.Infrastructure;
using Koan.Data.Relational.Npgsql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.Postgres.Discovery;

internal class PostgresDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<PostgresDiscoveryAdapter> logger,
    IHostEnvironment? environment = null) : ServiceDiscoveryAdapterBase(configuration, logger)
{
    private static readonly PostgresProvider ProbeDialect = new();

    public override string ServiceName => Constants.Provider;
    public override string[] Aliases => ["postgresql", "npgsql"];

    protected override Type GetFactoryType() => typeof(PostgresProvider);

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Constants.Configuration.ConnectionString] ??
        _configuration.GetConnectionString("Postgres") ??
        _configuration.GetConnectionString(Constants.DefaultSource);

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters)
    {
        try
        {
            var builder = NpgsqlConnector.Build(baseUrl);
            builder.Database = Value(parameters, "database") ??
                               _configuration[Constants.Configuration.Database] ??
                               EmptyAs(builder.Database, "Koan");

            // The operator's own connection string keeps its credentials; the default postgres account is a
            // development convenience for a candidate discovered as a local container, and in Production only
            // with consent. Credentials the application configured apply to any candidate.
            var explicitConfig = string.Equals(baseUrl, ReadExplicitConfiguration(), StringComparison.Ordinal);
            var emulator = !explicitConfig && IsLocalHost(builder.Host) && AdmitEmulatorDefaults();
            builder.Username = Value(parameters, "username") ??
                               _configuration[Constants.Configuration.Username] ??
                               (emulator ? EmptyAs(builder.Username, "postgres") : builder.Username);
            builder.Password = Value(parameters, "password") ??
                               _configuration[Constants.Configuration.Password] ??
                               (emulator ? EmptyAs(builder.Password, "postgres") : builder.Password);
            return builder.ConnectionString;
        }
        catch (Exception error)
        {
            ReportNormalizationFailure(baseUrl, error);
            return baseUrl;
        }
    }

    private int _announced;

    // One decision per host: Production refuses without consent, other environments warn once.
    private bool AdmitEmulatorDefaults()
    {
        var magic = new KoanMagic(
            Capability: "PostgreSQL emulator defaults (postgres account and password)",
            Risk: "a discovered PostgreSQL server would receive a published default credential.",
            Remedy: "configure the PostgreSQL connection string explicitly",
            Consent: Koan.Core.Configuration.Read(_configuration, Koan.Core.Infrastructure.Constants.Configuration.Discovery.AllowLocalInProduction, false));
        var allowMagic = Koan.Core.Configuration.Read(_configuration, Koan.Core.Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction, false);
        return Interlocked.Exchange(ref _announced, 1) == 0
            ? KoanEnv.Gate.Announce(magic, _logger, environment, allowMagic)
            : KoanEnv.Gate.Allows(magic, environment, allowMagic);
    }

    // Loopback, the Docker host gateway, or (inside a container) the compose service name; every host listed.
    private static bool IsLocalHost(string? hosts)
    {
        var list = (hosts ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return list.Length > 0 && list.All(static host =>
        {
            if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(host, "host.docker.internal", StringComparison.OrdinalIgnoreCase))
                return true;
            if (IPAddress.TryParse(host.Trim('[', ']'), out var address)) return IPAddress.IsLoopback(address);
            var service = typeof(PostgresProvider).GetCustomAttribute<KoanServiceAttribute>()?.Host;
            return KoanEnv.InContainer && !string.IsNullOrEmpty(service)
                   && string.Equals(host, service, StringComparison.OrdinalIgnoreCase);
        });
    }

    /// <summary>Shares the server-reach maintenance probe with PostgreSQL's D9 source node (R31).</summary>
    public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct) =>
        NpgsqlConnector.ProbeMaintenance(route, "postgres", ProbeDialect, ct);

    private static string? Value(IDictionary<string, object> parameters, string key) =>
        parameters.TryGetValue(key, out var value) ? Convert.ToString(value) : null;

    private static string EmptyAs(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;
}
