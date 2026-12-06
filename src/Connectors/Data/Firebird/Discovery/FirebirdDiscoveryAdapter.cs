using FirebirdSql.Data.FirebirdClient;
using Koan.Core.Orchestration;
using Koan.Core.Routes;
using Koan.Data.Connector.Firebird.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.Data.Connector.Firebird.Discovery;

internal class FirebirdDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<FirebirdDiscoveryAdapter> logger) : ServiceDiscoveryAdapterBase(configuration, logger)
{
    private static readonly FirebirdProvider ProbeDialect = new();

    public override string ServiceName => Constants.Service;
    public override string[] Aliases => [];
    protected override Type GetFactoryType() => typeof(FirebirdProvider);

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Constants.Configuration.ConnectionString] ??
        _configuration.GetConnectionString("Firebird") ??
        _configuration.GetConnectionString(Constants.DefaultSource);

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters)
    {
        try
        {
            var builder = FirebirdConnector.Build(baseUrl);
            builder.Database = Value(parameters, "database") ??
                               _configuration[Constants.Configuration.Database] ??
                               EmptyAs(builder.Database, Constants.DefaultDatabase);
            builder.UserID = Value(parameters, "userId") ??
                             _configuration[Constants.Configuration.UserId] ??
                             EmptyAs(builder.UserID, "SYSDBA");
            builder.Password = Value(parameters, "password") ??
                               _configuration[Constants.Configuration.Password] ??
                               EmptyAs(builder.Password, "masterkey");
            return builder.ConnectionString;
        }
        catch (Exception error)
        {
            ReportNormalizationFailure(baseUrl, error);
            return baseUrl;
        }
    }

    public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct) =>
        FirebirdConnector.ProbeMaintenance(route, ProbeDialect, ct);

    private static string? Value(IDictionary<string, object> parameters, string key) =>
        parameters.TryGetValue(key, out var value) ? Convert.ToString(value) : null;
    private static string EmptyAs(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
}
