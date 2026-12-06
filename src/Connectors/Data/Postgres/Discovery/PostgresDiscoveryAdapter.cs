using Koan.Core;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Routes;
using Koan.Data.Connector.Postgres.Infrastructure;
using Koan.Data.Relational.Npgsql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.Postgres.Discovery;

internal sealed class PostgresDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<PostgresDiscoveryAdapter> logger) : ServiceDiscoveryAdapterBase(configuration, logger)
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
            builder.Username = Value(parameters, "username") ??
                               _configuration[Constants.Configuration.Username] ??
                               EmptyAs(builder.Username, "postgres");
            builder.Password = Value(parameters, "password") ??
                               _configuration[Constants.Configuration.Password] ??
                               EmptyAs(builder.Password, "postgres");
            return builder.ConnectionString;
        }
        catch (Exception error)
        {
            ReportNormalizationFailure(baseUrl, error);
            return baseUrl;
        }
    }

    /// <summary>Shares the server-reach maintenance probe with PostgreSQL's D9 source node (R31).</summary>
    public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct) =>
        NpgsqlConnector.ProbeMaintenance(route, "postgres", ProbeDialect, ct);

    private static string? Value(IDictionary<string, object> parameters, string key) =>
        parameters.TryGetValue(key, out var value) ? Convert.ToString(value) : null;

    private static string EmptyAs(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;
}
