using System.Data.Common;
using System.Net;
using System.Reflection;
using Koan.Core;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Services;
using Koan.Data.Connector.SqlServer.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Koan.Core.Routes;

namespace Koan.Data.Connector.SqlServer.Discovery;

internal class SqlServerDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<SqlServerDiscoveryAdapter> logger,
    SqlServerProvider? provider = null,
    IHostEnvironment? environment = null) : ServiceDiscoveryAdapterBase(configuration, logger)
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

            // Credentials the application configured apply to any candidate. The emulator fallbacks (the sa
            // account and its published password, an accepted self-signed certificate) are a development
            // convenience for a local container only, and in Production only with consent.
            var emulator = IsLocalHost(builder.DataSource) && AdmitEmulatorDefaults();
            builder.UserID = Value(parameters, "userId") ??
                             _configuration[Constants.Configuration.UserId] ??
                             (emulator ? EmptyAs(builder.UserID, "sa") : builder.UserID);
            builder.Password = Value(parameters, "password") ??
                               _configuration[Constants.Configuration.Password] ??
                               (emulator ? EmptyAs(builder.Password, "Your_password123") : builder.Password);
            if (emulator && !Declares(baseUrl, "TrustServerCertificate", "Trust Server Certificate", "Encrypt"))
                builder.TrustServerCertificate = true;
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
            Capability: "SQL Server emulator defaults (sa account, default password, trusted self-signed certificate)",
            Risk: "a discovered SQL Server would receive a published password and have its TLS certificate accepted unchecked.",
            Remedy: "configure the SQL Server connection string explicitly",
            Consent: Koan.Core.Configuration.Read(_configuration, Koan.Core.Infrastructure.Constants.Configuration.Discovery.AllowLocalInProduction, false));
        var allowMagic = Koan.Core.Configuration.Read(_configuration, Koan.Core.Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction, false);
        return Interlocked.Exchange(ref _announced, 1) == 0
            ? KoanEnv.Gate.Announce(magic, _logger, environment, allowMagic)
            : KoanEnv.Gate.Allows(magic, environment, allowMagic);
    }

    // Loopback, the Docker host gateway, or (inside a container) the compose service name.
    private static bool IsLocalHost(string? dataSource)
    {
        var host = (dataSource ?? string.Empty).Trim();
        if (host.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) host = host[4..];
        var end = host.IndexOfAny([',', '\\']);
        if (end >= 0) host = host[..end];
        host = host.Trim();
        if (host is "." or "(local)" || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || string.Equals(host, "host.docker.internal", StringComparison.OrdinalIgnoreCase))
            return true;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var address)) return IPAddress.IsLoopback(address);
        var service = typeof(SqlServerProvider).GetCustomAttribute<KoanServiceAttribute>()?.Host;
        return KoanEnv.InContainer && !string.IsNullOrEmpty(service)
               && string.Equals(host, service, StringComparison.OrdinalIgnoreCase);
    }

    // Whether the operator's own connection string already states one of these keys.
    private static bool Declares(string baseUrl, params string[] keys)
    {
        try
        {
            var raw = new DbConnectionStringBuilder { ConnectionString = baseUrl };
            return keys.Any(raw.ContainsKey);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public override ValueTask<ProbeResult> Probe(string route, CancellationToken ct) =>
        SqlServerConnector.ProbeMaintenance(route, _provider, ct);

    private static string? Value(IDictionary<string, object> parameters, string key) =>
        parameters.TryGetValue(key, out var value) ? Convert.ToString(value) : null;
    private static string EmptyAs(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;
}
