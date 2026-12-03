using System.Text.Json;
using Couchbase;
using Couchbase.Core.IO.Authentication.Authenticators;
using Couchbase.Core.IO.Serializers;
using Koan.Core;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Data.Connector.Couchbase.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Koan.Core.Failures;
using Koan.Core.Routes;

namespace Koan.Data.Connector.Couchbase.Discovery;

internal sealed class CouchbaseDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<CouchbaseDiscoveryAdapter> logger) : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Constants.Discovery.ServiceName;
    public override string[] Aliases => [Constants.Alias];

    protected override Type GetFactoryType() => typeof(CouchbaseAdapterFactory);

    protected override string? ReadExplicitConfiguration() =>
        _configuration[Constants.Configuration.ConnectionString] ??
        _configuration.GetConnectionString("Couchbase") ??
        _configuration.GetConnectionString(Constants.DefaultSource);

    protected override IEnumerable<DiscoveryCandidate> GetEnvironmentCandidates()
    {
        var values = Environment.GetEnvironmentVariable(Constants.Discovery.CouchbaseUrls) ??
                     Environment.GetEnvironmentVariable(Constants.Discovery.CouchbaseAliasUrls);
        return string.IsNullOrWhiteSpace(values)
            ? []
            : values.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(static value => new DiscoveryCandidate(
                    Normalize(value),
                    "environment-couchbase-urls",
                    DiscoveryCandidatePriority.Environment));
    }

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters) =>
        Normalize(baseUrl);

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        Task<ICluster>? connecting = null;
        try
        {
            var options = new ClusterOptions
            {
                ConnectionString = Normalize(route),
                Serializer = SystemTextJsonSerializer.Create(new JsonSerializerOptions())
            };
            options.WithAuthenticator(new PasswordAuthenticator(
                _configuration[Constants.Configuration.Username] ?? "Administrator",
                _configuration[Constants.Configuration.Password] ?? "password"));
            connecting = Cluster.ConnectAsync(options);
            using var cluster = await connecting.WaitAsync(ct).ConfigureAwait(false);
            // A ping reports each service's state instead of throwing; only an answered one means the cluster is there.
            var report = await cluster.PingAsync().WaitAsync(ct).ConfigureAwait(false);
            return report.Services.Values.SelectMany(static endpoints => endpoints)
                .Any(static endpoint => endpoint.State == global::Couchbase.Diagnostics.ServiceState.Ok)
                ? ProbeResult.Reached("Couchbase answered a ping.")
                : ProbeResult.Failed(AdapterReason.Unreachable, "No Couchbase service answered the ping.",
                    "Start Couchbase at this address, or configure a reachable Couchbase cluster.");
        }
        catch (Exception error)
        {
            // A connection abandoned at the deadline still completes; dispose it then.
            if (connecting is { IsCompleted: false })
                _ = connecting.ContinueWith(static opened => opened.Result.Dispose(),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
            return Unanswered(error);
        }
    }

    private static string Normalize(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.StartsWith("couchbase://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("couchbases://", StringComparison.OrdinalIgnoreCase))
            return trimmed.EndsWith(":8091", StringComparison.Ordinal) ? trimmed[..^":8091".Length] : trimmed;
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return "couchbase://" + StripConsolePort(trimmed[7..]);
        if (trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return "couchbases://" + StripConsolePort(trimmed[8..]);
        return "couchbase://" + trimmed;

        // 8091 is the web-console port, not an SDK bootstrap port: a port-qualified
        // couchbase://host:8091 connection string never receives a config stream (0 nodes).
        // The conventional candidate is the console URL, so the console port is dropped and the
        // SDK falls back to its own bootstrap ports.
        static string StripConsolePort(string hostPort) =>
            hostPort.EndsWith(":8091", StringComparison.Ordinal) ? hostPort[..^":8091".Length] : hostPort;
    }
}
