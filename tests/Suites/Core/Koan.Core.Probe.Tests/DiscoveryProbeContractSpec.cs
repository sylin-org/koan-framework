using System.Reflection;
using Koan.Core.Routes;
using Koan.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Koan.Core.Probe.Tests;

/// <summary>
/// The probe contract of <see cref="AdapterConformance"/> on every discovery adapter that is not yet a node: asked
/// about a loopback port where nothing listens, each answers Unreachable within the time it was given, without a throw.
/// Each row is the adapter's own route form pointing at that port. A row leaves when its family rebuild makes the
/// adapter a node and its own test project derives the class (register R21).
/// </summary>
public sealed class DiscoveryProbeContractSpec
{
    public static TheoryData<string, string, string> Adapters() => new()
    {
        { "Koan.AI.Connector.ComfyUi", "Koan.AI.Connector.ComfyUi.Discovery.ComfyUiDiscoveryAdapter", "http://127.0.0.1:{port}" },
        { "Koan.AI.Connector.LlamaCpp", "Koan.AI.Connector.LlamaCpp.Discovery.LlamaCppDiscoveryAdapter", "http://127.0.0.1:{port}" },
        { "Koan.AI.Connector.LMStudio", "Koan.AI.Connector.LMStudio.Discovery.LMStudioDiscoveryAdapter", "http://127.0.0.1:{port}" },
        { "Koan.AI.Connector.Ollama", "Koan.AI.Connector.Ollama.Discovery.OllamaDiscoveryAdapter", "http://127.0.0.1:{port}" },
        { "Koan.Communication.Connector.RabbitMq", "Koan.Communication.Connector.RabbitMq.Discovery.RabbitMqDiscoveryAdapter", "amqp://probe:probe@127.0.0.1:{port}/" },
        { "Koan.Data.Connector.Cockroach", "Koan.Data.Connector.Cockroach.Discovery.CockroachDiscoveryAdapter", "Host=127.0.0.1;Port={port};Database=koan;Username=probe;Password=probe" },
        { "Koan.Data.Connector.Couchbase", "Koan.Data.Connector.Couchbase.Discovery.CouchbaseDiscoveryAdapter", "couchbase://127.0.0.1:{port}" },
        { "Koan.Data.Connector.CouchDb", "Koan.Data.Connector.CouchDb.Discovery.CouchDbDiscoveryAdapter", "http://127.0.0.1:{port}" },
        { "Koan.Data.Connector.Firebird", "Koan.Data.Connector.Firebird.Discovery.FirebirdDiscoveryAdapter", "DataSource=127.0.0.1;Port={port};Database=koan.fdb;User=SYSDBA;Password=probe" },
        { "Koan.Data.Connector.Mongo", "Koan.Data.Connector.Mongo.Discovery.MongoDiscoveryAdapter", "mongodb://127.0.0.1:{port}" },
        { "Koan.Data.Connector.MySql", "Koan.Data.Connector.MySql.Discovery.MySqlDiscoveryAdapter", "Server=127.0.0.1;Port={port};Database=koan;User ID=probe;Password=probe" },
        { "Koan.Data.Connector.Postgres", "Koan.Data.Connector.Postgres.Discovery.PostgresDiscoveryAdapter", "Host=127.0.0.1;Port={port};Database=koan;Username=probe;Password=probe" },
        { "Koan.Data.Connector.SqlServer", "Koan.Data.Connector.SqlServer.Discovery.SqlServerDiscoveryAdapter", "Server=127.0.0.1,{port};Database=koan;User Id=probe;Password=probe;TrustServerCertificate=true" },
        { "Koan.Data.Vector.Connector.Chroma", "Koan.Data.Vector.Connector.Chroma.Discovery.ChromaDiscoveryAdapter", "http://127.0.0.1:{port}" },
        { "Koan.Data.Vector.Connector.ElasticSearch", "Koan.Data.Vector.Connector.ElasticSearch.Discovery.ElasticSearchDiscoveryAdapter", "http://127.0.0.1:{port}" },
        { "Koan.Data.Vector.Connector.Milvus", "Koan.Data.Vector.Connector.Milvus.Discovery.MilvusDiscoveryAdapter", "http://127.0.0.1:{port}" },
        { "Koan.Data.Vector.Connector.OpenSearch", "Koan.Data.Vector.Connector.OpenSearch.Discovery.OpenSearchDiscoveryAdapter", "http://127.0.0.1:{port}" },
        { "Koan.Data.Vector.Connector.PgVector", "Koan.Data.Vector.Connector.PgVector.Discovery.PgVectorDiscoveryAdapter", "Host=127.0.0.1;Port={port};Database=koan;Username=probe;Password=probe" },
        { "Koan.Data.Vector.Connector.Qdrant", "Koan.Data.Vector.Connector.Qdrant.Discovery.QdrantDiscoveryAdapter", "http://127.0.0.1:{port}" },
        { "Koan.Data.Vector.Connector.Weaviate", "Koan.Data.Vector.Connector.Weaviate.Discovery.WeaviateDiscoveryAdapter", "http://127.0.0.1:{port}" },
        { "Koan.Redis", "Koan.Redis.Discovery.RedisDiscoveryAdapter", "127.0.0.1:{port}" }
    };

    [Theory(DisplayName = "an unreachable address yields Unreachable within the timeout, without a throw")]
    [MemberData(nameof(Adapters))]
    public async Task Unreachable_route_answers_unreachable(string assembly, string adapter, string route)
    {
        var probe = Create(assembly, adapter);
        try
        {
            await AdapterConformance.ProbeHolds(probe, route.Replace("{port}", AdapterConformance.ClosedPort().ToString()));
        }
        finally
        {
            (probe as IDisposable)?.Dispose();
        }
    }

    // A discovery adapter is built from configuration and a logger, as the host builds it.
    private static IAdapterProbe Create(string assembly, string adapter)
    {
        var type = Assembly.Load(assembly).GetType(adapter, throwOnError: true)!;
        var configuration = new ConfigurationBuilder().Build();
        var constructor = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .OrderByDescending(static candidate => candidate.GetParameters().Length)
            .First();
        var arguments = constructor.GetParameters().Select(parameter =>
            parameter.ParameterType == typeof(IConfiguration) ? configuration
            : parameter.ParameterType == typeof(ILogger) ? NullLogger.Instance
            : parameter.ParameterType.IsGenericType && parameter.ParameterType.GetGenericTypeDefinition() == typeof(ILogger<>)
                ? typeof(NullLogger<>).MakeGenericType(parameter.ParameterType.GetGenericArguments()[0])
                    .GetField(nameof(NullLogger<object>.Instance))!.GetValue(null)
            : parameter.HasDefaultValue ? parameter.DefaultValue
            : throw new InvalidOperationException($"{type.Name} takes {parameter.ParameterType.Name}, which this fixture does not supply."))
            .ToArray();
        return (IAdapterProbe)constructor.Invoke(arguments);
    }
}
