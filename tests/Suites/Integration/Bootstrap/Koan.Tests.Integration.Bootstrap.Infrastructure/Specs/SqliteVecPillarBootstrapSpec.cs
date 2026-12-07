using System;
using System.IO;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Testing.Integration;
using Xunit;

namespace Koan.Tests.Integration.Bootstrap.Infrastructure.Specs;

/// <summary>
/// Boot-smoke for the durable in-process vector floor (per ARCH-0079). Proves the sqlite-vec connector is
/// discovered through real <c>AddKoan()</c>, loads its embedded native <c>vec0</c> extension, and performs a
/// real k-NN round-trip against a file-backed store — durable vectors with no server. The native binary is
/// embedded and self-extracted, so this exercises the exact load path a single-file publish would.
/// </summary>
public sealed class SqliteVecPillarBootstrapSpec
{
    [VectorAdapter("sqlitevec")]
    public sealed class SqliteVecDoc : Entity { }

    [Fact(Explicit = true)]
    public async Task AddKoan_loads_vec0_and_ranks_durably()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"koan-vectest-{Guid.NewGuid():N}.db");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Environment", "Test")
                .WithSetting("Koan:Data:SqliteVec:ConnectionString", $"Data Source={dbPath}")
                .ConfigureServices(services => services.AddKoan(koan =>
                    koan.Data.Source("Default").Vector<SqliteVecDoc>(space => space
                        .Name("sqlitevec-bootstrap")
                        .Dimensions(3)
                        .Metric(VectorMetric.Cosine)
                        .Visibility(VectorVisibility.Session))))
                .Start();

            await Vector<SqliteVecDoc>.Save("east", [1f, 0f, 0f]);
            await Vector<SqliteVecDoc>.Save("north", [0f, 1f, 0f]);

            var result = await Vector<SqliteVecDoc>.Search([0.9f, 0.1f, 0f], query => query.Top(2));
            result.Items.Should().HaveCount(2);
            result.Items[0].Id.Should().Be("east", "vec0 cosine k-NN must rank the east vector first");

            // Persisted + retrievable by id (the durable differentiator over the in-memory floor).
            var roundTrip = await Vector<SqliteVecDoc>.GetEmbedding("east");
            roundTrip.Should().NotBeNull();
            roundTrip!.Length.Should().Be(3);
        }
        finally
        {
            try { File.Delete(dbPath); } catch { /* best effort */ }
        }
    }
}
