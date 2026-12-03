using Koan.Core;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Data.Connector.Cockroach.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Npgsql;
using Koan.Core.Routes;
using Koan.Core.Failures;

namespace Koan.Data.Connector.Cockroach.Discovery;

internal sealed class CockroachDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<CockroachDiscoveryAdapter> logger) : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Constants.Provider;
    public override string[] Aliases => [Constants.Alias];

    protected override Type GetFactoryType() => typeof(CockroachAdapterFactory);

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Constants.Configuration.ConnectionString] ??
        _configuration.GetConnectionString("Cockroach") ??
        _configuration.GetConnectionString("CockroachDB") ??
        _configuration.GetConnectionString(Constants.DefaultSource);

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters)
    {
        try
        {
            var builder = Build(baseUrl);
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

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            await using var connection = new NpgsqlConnection(route);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("SELECT 1", connection);
            var answer = Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false));
            return answer == 1
                ? ProbeResult.Reached("CockroachDB answered a read-only query.")
                : ProbeResult.Failed(AdapterReason.Unreachable, "CockroachDB answered the probe query unexpectedly.",
                    "Point this route at a CockroachDB server.");
        }
        catch (PostgresException error) when (error.SqlState == "3D000")
        {
            // The server answered and the credentials work; the Koan database does not exist
            // yet. Managed lifecycle creates it before the first schema DDL, so this is
            // reachable - a fresh zero-configuration server must be discoverable, not refused.
            return ProbeResult.Reached("CockroachDB answered; its database does not exist yet and is created on first use.");
        }
        catch (Exception error)
        {
            return Unanswered(error);
        }
    }

    private static NpgsqlConnectionStringBuilder Build(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("cockroach" or "postgres" or "postgresql"))
            return new NpgsqlConnectionStringBuilder(value);

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 26257,
            SslMode = SslMode.Disable
        };
        var user = uri.UserInfo.Split(':', 2);
        if (user.Length > 0 && user[0].Length > 0) builder.Username = Uri.UnescapeDataString(user[0]);
        if (user.Length > 1) builder.Password = Uri.UnescapeDataString(user[1]);
        if (uri.AbsolutePath.Length > 1) builder.Database = Uri.UnescapeDataString(uri.AbsolutePath[1..]);
        return builder;
    }

    private static string? Value(IDictionary<string, object> parameters, string key) =>
        parameters.TryGetValue(key, out var value) ? Convert.ToString(value) : null;

    private static string EmptyAs(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value;
}
