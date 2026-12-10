using Koan.Communication.Infrastructure;
using Koan.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.Communication.Adapters;

/// <summary>
/// The one advisory a broker connector gives about its connection: in Production, a connection that is not TLS carries
/// every envelope, signed or not, readable and alterable in transit. The connector still connects; the host's operator
/// hears of it once, naming the endpoint host.
/// </summary>
public static class BrokerTransportSecurity
{
    /// <summary>
    /// Warns once, in Production only, that the connection to <paramref name="host"/> is not TLS. Nothing is said when
    /// <paramref name="secure"/> or outside Production.
    /// </summary>
    /// <param name="provider">The connector's provider id.</param>
    /// <param name="host">The broker endpoint's host; never a credential.</param>
    /// <param name="secure">Whether the connection is TLS.</param>
    /// <param name="environment">The host's environment.</param>
    /// <param name="configuration">The host's configuration, for its framework-wide consent.</param>
    /// <param name="logger">Where the warning goes.</param>
    public static void Advise(
        string provider,
        string host,
        bool secure,
        IHostEnvironment? environment,
        IConfiguration? configuration,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(logger);
        if (secure) return;

        var magic = new KoanMagic(
            Constants.Mesh.PlaintextBrokerCapability,
            "Envelopes cross the network readable and alterable in transit, and the broker credential is not protected.",
            "connect over TLS (an amqps:// route, or ssl=true in the Redis connection string)");
        var verdict = KoanEnv.Gate.Evaluate(
            magic,
            environment,
            Koan.Core.Configuration.Read(
                configuration, Koan.Core.Infrastructure.Constants.Configuration.Koan.AllowMagicInProduction, false));
        // The Gate names Production: it refuses there, or allows by consent. Anywhere lower says nothing.
        if (verdict is not (MagicVerdict.Refused or MagicVerdict.AllowedByConsent)) return;

        logger.LogWarning(
            "Koan Communication {Provider} connects to broker host {Host} without TLS in Production. {Risk} " +
            "Connect over TLS: an amqps:// route, or ssl=true in the Redis connection string.",
            provider,
            host,
            magic.Risk);
    }
}
