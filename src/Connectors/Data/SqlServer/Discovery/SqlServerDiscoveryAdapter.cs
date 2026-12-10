using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Data.Connector.SqlServer.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Routes;

namespace Koan.Data.Connector.SqlServer.Discovery;

internal sealed class SqlServerDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<SqlServerDiscoveryAdapter> logger,
    SqlServerProvider? provider = null) : ServiceDiscoveryAdapterBase(configuration, logger)
{
    private readonly SqlServerProvider _provider = provider ?? new SqlServerProvider();

    public override string ServiceName => Constants.Service;
    public override string[] Aliases => [Constants.Provider, "microsoft.sqlserver"];
    protected override Type GetFactoryType() => typeof(SqlServerProvider);

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Constants.Configuration.ConnectionString] ??
        _configuration.GetConnectionString("SqlServer") ??
        _configuration.GetConnectionString("MSSQL") ??
        _configuration.GetConnectionString(Constants.DefaultSource);

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters)
    {
        try
        {
            var builder = SqlServerConnector.Build(baseUrl);
            builder.InitialCatalog = Value(parameters, "database") ??
                                     _configuration[Constants.Configuration.Database] ??
                                     EmptyAs(builder.InitialCatalog, "Koan");

            // The operator's own connection string keeps its TLS settings and credentials; the emulator
            // defaults belong only to a candidate this adapter discovered as a local container.
            if (string.Equals(baseUrl, ReadExplicitConfiguration(), StringComparison.Ordinal))
                return builder.ConnectionString;

            builder.UserID = Value(parameters, "userId") ??
                             _configuration[Constants.Configuration.UserId] ??
                             EmptyAs(builder.UserID, "sa");
            builder.Password = Value(parameters, "password") ??
                               _configuration[Constants.Configuration.Password] ??
                               EmptyAs(builder.Password, "Your_password123");
            builder.TrustServerCertificate = true;
            return builder.ConnectionString;
        }
        catch (Exception error)
        {
            ReportNormalizationFailure(baseUrl, error);
            return baseUrl;
        }
    }

    public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct) =>
        SqlServerConnector.ProbeMaintenance(route, _provider, ct);

    private static string? Value(IDictionary<string, object> parameters, string key) =>
        parameters.TryGetValue(key, out var value) ? Convert.ToString(value) : null;
    private static string EmptyAs(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
}
