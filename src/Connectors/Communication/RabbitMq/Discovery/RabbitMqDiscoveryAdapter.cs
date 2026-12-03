using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using RabbitMQ.Client;
using Constants = Koan.Communication.Connector.RabbitMq.Infrastructure.Constants;
using Koan.Core.Routes;
using Koan.Core.Failures;

namespace Koan.Communication.Connector.RabbitMq.Discovery;

/// <summary>Canonical RabbitMQ discovery, including an actual AMQP connection probe.</summary>
internal sealed class RabbitMqDiscoveryAdapter(
    IConfiguration configuration,
    ILogger<RabbitMqDiscoveryAdapter> logger)
    : ServiceDiscoveryAdapterBase(configuration, logger)
{
    public override string ServiceName => Constants.Broker.ServiceName;

    protected override Type GetFactoryType() => typeof(RabbitMqServiceDescriptor);

    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            var factory = new ConnectionFactory { Uri = new Uri(route) };
            await using var connection = await factory.CreateConnectionAsync(ct).ConfigureAwait(false);
            return connection.IsOpen
                ? ProbeResult.Reached("RabbitMQ accepted an AMQP connection.")
                : ProbeResult.Failed(AdapterReason.Unreachable, "RabbitMQ closed the AMQP connection at once.",
                    "Point this route at a running RabbitMQ broker.");
        }
        catch (Exception error)
        {
            return Unanswered(error);
        }
    }

    protected override string? ReadExplicitConfiguration()
        => _configuration.GetConnectionString(Constants.Configuration.ConnectionStringName);

    protected override IEnumerable<DiscoveryCandidate> GetEnvironmentCandidates()
    {
        var candidates = new List<DiscoveryCandidate>();
        Add(candidates, Environment.GetEnvironmentVariable(Constants.Broker.EnvironmentUrl), "environment-rabbitmq-url");
        return candidates;
    }

    protected override string? ReadAspireServiceDiscovery()
        => _configuration["services:rabbitmq:default:0"];

    protected override string ApplyConnectionParameters(string baseUrl, IDictionary<string, object> parameters)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || !string.IsNullOrWhiteSpace(uri.UserInfo))
            return baseUrl;

        var username = _configuration[Constants.Configuration.Username] ?? Constants.Broker.DefaultUsername;
        var password = _configuration[Constants.Configuration.Password] ?? Constants.Broker.DefaultPassword;
        var builder = new UriBuilder(uri)
        {
            UserName = username,
            Password = password
        };
        return builder.Uri.ToString();
    }


    private static void Add(ICollection<DiscoveryCandidate> candidates, string? value, string method)
    {
        if (!string.IsNullOrWhiteSpace(value))
            candidates.Add(new DiscoveryCandidate(value, method, DiscoveryCandidatePriority.Environment));
    }
}
