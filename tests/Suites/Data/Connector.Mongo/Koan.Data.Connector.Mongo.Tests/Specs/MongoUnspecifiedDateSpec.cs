using Koan.Core.Scope;
using Koan.Data.Connector.Mongo.Runtime;
using Koan.Data.Core.Scope;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;

namespace Koan.Data.Connector.Mongo.Tests.Specs;

/// <summary>
/// A DateTime of Kind Unspecified (for example a naive SQLite TEXT timestamp) is a UTC wall clock: Koan never assumes a
/// zone, so Mongo stores the same ticks as a UTC BSON date and never shifts them through the process-local zone. Pure
/// BSON mapping; no Mongo server is involved, so this runs without Docker.
/// </summary>
public sealed class MongoUnspecifiedDateSpec
{
    private static readonly DateTime Wall = new(2026, 3, 4, 5, 6, 7, DateTimeKind.Unspecified);

    public sealed class DatedProbe : Entity
    {
        public DateTime When { get; set; }
    }

    [Fact(DisplayName = "Mongo: an Unspecified DateTime is stored as the same ticks in UTC, on every write path")]
    public void Unspecified_datetime_is_a_utc_wall_clock()
    {
        var services = new ServiceCollection();
        services.AddSingleton(new DataScopePlan(ScopePlan.Empty));
        using var provider = services.BuildServiceProvider();
        var codec = new MongoBsonDocumentCodec<DatedProbe, string>(provider, "Default", mapping: null);

        codec.EncodeValue(Wall).AsBsonDateTime.ToUniversalTime().Ticks.Should().Be(Wall.Ticks);
        MongoValues.FromNeutral(Wall).AsBsonDateTime.ToUniversalTime().Ticks.Should().Be(Wall.Ticks);
        MongoValues.FromJsonNode(System.Text.Json.Nodes.JsonValue.Create(Wall)).AsBsonDateTime
            .ToUniversalTime().Ticks.Should().Be(Wall.Ticks);
        MongoValues.ToBsonDate(Wall).ToUniversalTime().Ticks.Should().Be(Wall.Ticks);
    }

    [Fact(DisplayName = "Mongo: a Utc DateTime is unchanged and a Local DateTime converts to its UTC instant")]
    public void Utc_and_local_keep_their_instant()
    {
        var utc = DateTime.SpecifyKind(Wall, DateTimeKind.Utc);
        MongoValues.ToBsonDate(utc).ToUniversalTime().Should().Be(utc);
        var local = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Local);
        MongoValues.ToBsonDate(local).ToUniversalTime().Should().Be(local.ToUniversalTime());
    }
}
