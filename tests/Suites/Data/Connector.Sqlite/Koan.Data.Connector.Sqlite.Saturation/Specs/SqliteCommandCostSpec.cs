using Koan.Core;
using System.Diagnostics;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Commands;
using Koan.Testing.Integration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Koan.Testing.Shared;

namespace Koan.Data.Connector.Sqlite.Saturation.Specs;

/// <summary>
/// DATA-0167 measured: the cost of a number against a store that already holds twenty thousand rows, which is why no
/// mark is kept in memory. Both sides are measured here, so a slow machine slows both: a read that scanned the table
/// would cost more than a whole command. A timing ratio is a Saturation claim (TEST-0004); the Contract suite proves
/// the numbering itself (the next number follows the highest, a refusal gives it back) on a few rows.
/// </summary>
public sealed class SqliteCommandCostSpec(SqliteFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<SqliteFixture>(fixture, output)
{
    [Storage(Name = "KOAN_COST_SLIP")]
    public sealed class CostSlip : Entity
    {
        public static readonly Sequence Numbers = Sequence.Of<CostSlip>(slip => slip.Number);

        [Index(Name = "ix_cost_slip_number", Unique = true)] public long Number { get; set; }
        public string Sender { get; set; } = "";
        public string Body { get; set; } = "";
    }

    [Storage(Name = "KOAN_COST_STUB")]
    public sealed class CostStub : Entity
    {
        public string Note { get; set; } = "";
    }

    /// <summary>Numbers a slip and throws nothing.</summary>
    public sealed record NumberASlip(string Sender, int Ordinal) : ICommand<long>
    {
        public async Task<Outcome<long>> Run(CancellationToken ct)
        {
            var number = await CostSlip.Numbers.Next(ct);
            await new CostSlip { Sender = Sender, Body = $"numbered {Ordinal}", Number = number }.Save(ct);
            return new Outcome<long>.Done(number);
        }
    }

    /// <summary>Reads nothing and writes nothing numbered, so the difference from <see cref="NumberASlip"/> is what a number costs.</summary>
    public sealed record SaveAStub : ICommand<bool>
    {
        public async Task<Outcome<bool>> Run(CancellationToken ct)
        {
            await new CostStub { Note = "unnumbered" }.Save(ct);
            return new Outcome<bool>.Done(true);
        }
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static T Done<T>(Outcome<T> outcome) => outcome.Should().BeOfType<Outcome<T>.Done>().Which.Result;

    [Fact(DisplayName = "Sqlite: a number read from a store of twenty thousand rows costs a small part of a command")]
    public async Task A_number_read_from_the_store_costs_a_small_part_of_a_command()
    {
        RequireBackingStore();
        var path = Path.Combine(Path.GetTempPath(), $"koan-command-cost-{Guid.CreateVersion7():n}.db");
        try
        {
            await using var host = await KoanIntegrationHost.Configure()
                .WithSetting("Koan:Data:Sources:Default:Adapter", "sqlite")
                .WithSetting("Koan:Data:Sources:Default:ConnectionString", $"Data Source={path}")
                .ConfigureServices(services => services.AddKoan())
                .Start(Cancellation);
            // First use belongs at boot (DATA-0166): the tables exist before the clock starts.
            await new CostSlip { Id = "first", Number = 0, Body = "first" }.Save(Cancellation);
            await new CostStub { Id = "first" }.Save(Cancellation);
            await CostSlip.Remove("first", Cancellation);
            await CostStub.Remove("first", Cancellation);

            await Enumerable.Range(1, 20_000).Select(number => new CostSlip { Number = number, Body = "seed" }).ToList().Save(Cancellation);

            const int rounds = 100;
            var clock = Stopwatch.StartNew();
            for (var round = 0; round < rounds; round++) Done(await new SaveAStub().Send(Cancellation));
            var unnumbered = clock.Elapsed;
            clock.Restart();
            for (var round = 0; round < rounds; round++) Done(await new NumberASlip("cost", round).Send(Cancellation));
            var numbered = clock.Elapsed;
            clock.Restart();
            using (await EntityContext.Hold("read only"))
                for (var round = 0; round < rounds; round++) await CostSlip.Numbers.Highest(Cancellation);
            var read = clock.Elapsed;

            Output.WriteLine($"over 20000 rows: unnumbered {unnumbered.TotalMilliseconds / rounds:F2} ms/command, numbered {numbered.TotalMilliseconds / rounds:F2} ms/command, " +
                             $"the read alone {read.TotalMilliseconds / rounds:F3} ms");
            read.Should().BeLessThan(unnumbered / 4, "the read is one row, however many the table holds, and is a small part of a command");
            (await CostSlip.Numbers.Highest(Cancellation)).Should().Be(20_000 + rounds);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var file in new[] { path, path + "-wal", path + "-shm" })
                KoanTestFolder.DeleteDatabase(file);
        }
    }
}
