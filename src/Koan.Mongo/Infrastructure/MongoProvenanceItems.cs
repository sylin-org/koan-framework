using Koan.Core.Hosting.Bootstrap;
using Koan.Mongo.Options;

namespace Koan.Mongo.Infrastructure;

internal static class MongoProvenanceItems
{
    private static readonly MongoBackendOptions Defaults = new();

    private static readonly IReadOnlyCollection<string> Consumers =
    [
        "Koan.Mongo.Options.MongoBackendOptionsConfigurator",
        "Koan.Mongo.Connections.MongoClientProvider"
    ];

    internal static readonly ProvenanceItem ConnectionString = new(
        Constants.Configuration.StandardConnectionString,
        "MongoDB Connection String",
        "Shared MongoDB endpoint used across Koan adapters.",
        IsSecret: false,
        MustSanitize: true,
        DefaultValue: Defaults.ConnectionString,
        DefaultConsumers: Consumers);
}
