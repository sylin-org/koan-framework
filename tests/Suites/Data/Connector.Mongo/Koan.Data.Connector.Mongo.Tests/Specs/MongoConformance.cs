using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Testing.Containers;
using Koan.Testing.Integration;
using MongoDB.Bson;
using MongoDB.Driver;
using Xunit;

namespace Koan.Data.Connector.Mongo.Tests.Specs;

/// <summary>
/// MongoDB's record-plane conformance suite: derives Data's single conformance class and supplies Mongo's routed
/// databases and unique-index drop hook.
/// </summary>
public sealed class MongoConformance(MongoFixture fixture, ITestOutputHelper output)
    : DataAdapterConformance<MongoFixture>(fixture, output)
{
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings()
    {
        var conn = Fixture.ConnectionString;
        return new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:conformance_a:Adapter"] = "mongo",
            ["Koan:Data:Sources:conformance_a:mongo:ConnectionString"] = conn,
            ["Koan:Data:Sources:conformance_a:mongo:Database"] = "koan_conf_a",
            ["Koan:Data:Sources:conformance_b:Adapter"] = "mongo",
            ["Koan:Data:Sources:conformance_b:mongo:ConnectionString"] = conn,
            ["Koan:Data:Sources:conformance_b:mongo:Database"] = "koan_conf_b",
        };
    }

    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential)
    {
        var cs = $"mongodb://koan:{credential}@127.0.0.1:{port}/koan?serverSelectionTimeoutMS=2000&connectTimeoutMS=2000";
        host.WithSetting("Koan:Data:Sources:Default:Adapter", "mongo")
            .WithSetting("Koan:Data:Sources:Default:ConnectionString", cs)
            .WithSetting("Koan:Data:Sources:Default:Database", "koan")
            .WithSetting("Koan:Data:Mongo:ConnectionString", cs)
            .WithSetting("Koan:Data:Mongo:Database", "koan");
    }

    protected override async Task DropReportedIndex(IReadOnlyDictionary<string, object?> report)
    {
        var database = new MongoClient(Fixture.ConnectionString).GetDatabase(Fixture.Database);
        await database.GetCollection<BsonDocument>((string)report["Collection"]!)
            .Indexes.DropOneAsync((string)report["Index"]!);
    }
}
