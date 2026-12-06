using Koan.Core.Orchestration;
using Koan.Core.Routes;
using Koan.Data.Connector.Cockroach.Infrastructure;
using Koan.Data.Relational.Npgsql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.Cockroach.Discovery;

internal sealed class CockroachDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<CockroachDiscoveryAdapter> logger) : ServiceDiscoveryAdapterBase(configuration, logger)
{
    private static readonly CockroachProvider ProbeDialect = new();

    public override string ServiceName => Constants.Provider;
    public override string[] Aliases => [Constants.Alias];

    protected override Type GetFactoryType() => typeof(CockroachProvider);

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Constants.Configuration.ConnectionString] ??
        _configuration.GetConnectionString("Cockroach") ??
        _configuration.GetConnectionString("CockroachDB") ??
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
                               EmptyAs(builder.Username, "root");
            var password = Value(parameters, "password") ?? _configuration[Constants.Configuration.Password];
            if (password is not null) builder.Password = password;
            return builder.ConnectionString;
        }
        catch (Exception error)
        {
            ReportNormalizationFailure(baseUrl, error);
            return baseUrl;
        }
    }

    /// <summary>Shares the server-reach maintenance probe with CockroachDB's D9 source node (R31).</summary>
    public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct) =>
        NpgsqlConnector.ProbeMaintenance(route, "defaultdb", ProbeDialect, ct);

    private static string? Value(IDictionary<string, object> parameters, string key) =>
        parameters.TryGetValue(key, out var value) ? Convert.ToString(value) : null;

    private static string EmptyAs(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;
}
