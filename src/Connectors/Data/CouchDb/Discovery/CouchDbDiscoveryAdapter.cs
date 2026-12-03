using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Data.Connector.CouchDb.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Routes;
using Koan.Core.Failures;

namespace Koan.Data.Connector.CouchDb.Discovery;

internal sealed class CouchDbDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<CouchDbDiscoveryAdapter> logger) : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Constants.Service;
    public override string[] Aliases => [];
    protected override Type GetFactoryType() => typeof(CouchDbAdapterFactory);

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Constants.Configuration.ConnectionString] ??
        _configuration.GetConnectionString("CouchDb") ??
        _configuration.GetConnectionString(Constants.DefaultSource);

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters)
    {
        var user = Value(parameters, "userId") ?? _configuration[Constants.Configuration.UserId];
        var password = Value(parameters, "password") ?? _configuration[Constants.Configuration.Password];
        if (string.IsNullOrWhiteSpace(user)) return baseUrl;
        try
        {
            var builder = new UriBuilder(baseUrl) { UserName = Uri.EscapeDataString(user) };
            if (!string.IsNullOrWhiteSpace(password)) builder.Password = Uri.EscapeDataString(password);
            return builder.Uri.ToString().TrimEnd('/');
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
            // The same tolerant reader the connection path uses: a couchdb:// URI probes
            // against its http form, carrying its credentials instead of pinging unauthenticated.
            var (endpoint, userId, password) = CouchDbEndpoint.Parse(route);
            using var client = new Runtime.CouchDbClient(endpoint.ToString(), userId, password);
            return await client.Ping(ct).ConfigureAwait(false)
                ? ProbeResult.Reached("CouchDB answered its welcome.")
                : ProbeResult.Failed(AdapterReason.Unreachable, "The server at this route did not answer as CouchDB.",
                    "Point this route at a running CouchDB server.");
        }
        catch (Exception error)
        {
            return Unanswered(error);
        }
    }

    private static string? Value(IDictionary<string, object> parameters, string key) =>
        parameters.TryGetValue(key, out var value) ? Convert.ToString(value) : null;
}
