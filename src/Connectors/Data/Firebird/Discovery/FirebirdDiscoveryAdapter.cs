using FirebirdSql.Data.FirebirdClient;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Data.Connector.Firebird.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Routes;
using Koan.Core.Failures;

namespace Koan.Data.Connector.Firebird.Discovery;

internal class FirebirdDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<FirebirdDiscoveryAdapter> logger) : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Constants.Service;
    public override string[] Aliases => [];
    protected override Type GetFactoryType() => typeof(FirebirdAdapterFactory);

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Constants.Configuration.ConnectionString] ??
        _configuration.GetConnectionString("Firebird") ??
        _configuration.GetConnectionString(Constants.DefaultSource);

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters)
    {
        try
        {
            var builder = FirebirdConnectionStrings.Normalize(baseUrl);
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

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            await using var connection = new FbConnection(route);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1 FROM RDB$DATABASE";
            var answer = Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false));
            return answer == 1
                ? ProbeResult.Reached("Firebird answered a read-only query.")
                : ProbeResult.Failed(AdapterReason.Unreachable, "Firebird answered the probe query unexpectedly.",
                    "Point this route at a Firebird server.");
        }
        catch (FbException error) when (Runtime.FirebirdDdlExecutor.IsDatabaseAbsent(error))
        {
            // The server answered and the credentials work; the Koan database does not exist
            // yet. Managed lifecycle creates it before the first schema DDL, so this is
            // reachable - a fresh zero-configuration server must be discoverable, not refused.
            return ProbeResult.Reached("Firebird answered; its database does not exist yet and is created on first use.");
        }
        catch (Exception error)
        {
            return Unanswered(error);
        }
    }

    private static string? Value(IDictionary<string, object> parameters, string key) =>
        parameters.TryGetValue(key, out var value) ? Convert.ToString(value) : null;
    private static string EmptyAs(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
}
