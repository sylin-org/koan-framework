using DuckDB.NET.Data;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Failures;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DuckDb.Tests.Specs;

public sealed class DuckDbInsertOnlySpec(DuckDbFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<DuckDbFixture>(fixture, output)
{
    [Fact(DisplayName = "DuckDb: duplicate insert preserves existing row and returns conflict")]
    public async Task Duplicate_preserves_physical_bytes_and_ordinary_save_still_updates()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        var repository = host.Services.GetRequiredService<IDataService>().GetRepository<InsertProbe, string>();
        DataCaps.Describe(repository, "duckdb").Has(DataCaps.Write.InsertOnly).Should().BeTrue();
        var insert = (IInsertOnlyRepository<InsertProbe, string>)repository;
        var original = new InsertProbe { Id = Guid.NewGuid().ToString("N"), Value = "original" };
        var receipt = await insert.Insert(original);
        receipt.Outcome.Should().Be(MutationOutcome.Inserted);
        receipt.CommitOutcome.Should().Be(DataCommitOutcome.Committed);
        var before = await StoredJson(original.Id);

        var conflict = await insert.Insert(new InsertProbe { Id = original.Id, Value = "replacement" });
        conflict.Key.Should().Be(original.Id);
        conflict.Outcome.Should().Be(MutationOutcome.Conflict);
        conflict.CommitOutcome.Should().Be(DataCommitOutcome.NotCommitted);
        conflict.Entity.Should().BeNull();
        (await StoredJson(original.Id)).Should().Be(before);

        original.Value = "ordinary save";
        await original.Save();
        (await StoredJson(original.Id)).Should().Contain("ordinary save");
    }

    [Fact(DisplayName = "DuckDb: generated identity is returned and non-identity unique constraint translates to UniqueValueConflictException")]
    public async Task Generated_identity_is_returned_and_nonidentity_constraints_translate_via_classifier()
    {
        RequireBackingStore();
        await using var host = await KoanIntegrationHost.Configure()
            .WithSettings(Fixture.SettingsForBoot())
            .ConfigureServices(services => services.AddKoan(koan =>
                koan.Data.Source("Default").Map<GeneratedProbe>(map => map
                    .Container("KOAN_DUCKDB_INSERT_GENERATED")
                    .Key(item => item.Id).Name("ID").Generated()
                    .Property(item => item.Value).Name("VALUE"))))
            .StartAsync(TestContext.Current.CancellationToken);

        var insert = (IInsertOnlyRepository<GeneratedProbe, long>)host.Services
            .GetRequiredService<IDataService>().GetRepository<GeneratedProbe, long>();
        var model = new GeneratedProbe { Value = Guid.NewGuid().ToString("N") };
        var receipt = await insert.Insert(model);
        model.Id.Should().BeGreaterThan(0);
        receipt.Key.Should().Be(model.Id);
        receipt.Entity!.Id.Should().Be(model.Id);
        receipt.CommitOutcome.Should().Be(DataCommitOutcome.Committed);

        await using var connection = new DuckDBConnection(Fixture.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var index = connection.CreateCommand();
        index.CommandText = "CREATE UNIQUE INDEX IF NOT EXISTS IX_KOAN_DUCKDB_INSERT_VALUE ON KOAN_DUCKDB_INSERT_GENERATED (VALUE)";
        await index.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        await FluentActions.Invoking(() => insert.Insert(new GeneratedProbe { Value = model.Value }))
            .Should().ThrowAsync<UniqueValueConflictException>();

        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM KOAN_DUCKDB_INSERT_GENERATED WHERE VALUE = $value";
        count.Parameters.Add(new DuckDBParameter("value", model.Value));
        Convert.ToInt64(await count.ExecuteScalarAsync(TestContext.Current.CancellationToken)).Should().Be(1);
    }

    [Fact(DisplayName = "DuckDb: non-generated default numeric identity rejects before native insert")]
    public async Task Non_generated_default_numeric_identity_rejects_before_native_insert()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        var repository = host.Services.GetRequiredService<IDataService>().GetRepository<NumericProbe, long>();
        var insert = (IInsertOnlyRepository<NumericProbe, long>)repository;
        await FluentActions.Invoking(() => insert.Insert(new NumericProbe()))
            .Should().ThrowAsync<NotSupportedException>();
    }

    private async Task<string> StoredJson(string id)
    {
        await using var connection = new DuckDBConnection(Fixture.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT \"Json\" FROM \"KOAN_DUCKDB_INSERT_PROBE\" WHERE \"Id\" = $id";
        command.Parameters.Add(new DuckDBParameter("id", id));
        return (string)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
    }

    [Storage(Name = "KOAN_DUCKDB_INSERT_NUMERIC_PROBE")]
    private sealed class NumericProbe : Entity<long>;

    [Storage(Name = "KOAN_DUCKDB_INSERT_PROBE")]
    private sealed class InsertProbe : Entity
    {
        public string Value { get; set; } = "";
    }

    private sealed class GeneratedProbe : Entity<long>
    {
        public string Value { get; set; } = "";
    }
}
