using System.Diagnostics;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Direct;
using Koan.Data.Core.Model;
using Koan.Testing.Containers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.Relational.TestKit;

/// <summary>
/// DATA-0162: a Direct query on a server engine reads at most one row past its MaxRows. A read-only one outside a caller's
/// transaction cancels its command at the bound, so the driver does not drain the rest: a row past the bound that cannot be
/// produced does not fail the read, and a result of 30,000,000 rows answers in milliseconds, on the entity-routed, untyped
/// and typed paths. A cell supplies the two statements in its dialect; whether a bounded read that writes completes stays in
/// the engine's own suite, because it is written in the engine's dialect.
/// </summary>
public abstract class RelationalDirectBoundedReadSpecs<TFixture>(TFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<TFixture>(fixture, output)
    where TFixture : KoanContainerFixture
{
    /// <summary>A statement whose sixth row cannot be produced (<c>1 / 0</c>): a read bounded at three rows never asks for it.</summary>
    protected abstract string FailsPastFiveRows { get; }

    /// <summary>A statement of about 30,000,000 rows in one column named <c>v</c>, which draining would not finish in a second.</summary>
    protected abstract string ThirtyMillionRows { get; }

    public sealed class BigRow
    {
        public int V { get; set; }
    }

    [Fact]
    public async Task An_entity_routed_direct_query_stops_at_its_bound_without_draining_the_result()
    {
        RequireBackingStore();
        await using var host = await Boot();
        var data = host.Services.GetRequiredService<IDataService>();
        IDirectSession Reads() => data
            .Direct(source: $"entity:{typeof(DirectBoundProbe).FullName}")
            .Effect(DataOperationEffect.Read)
            .WithMaxRows(3);

        var cut = await Reads().Query(FailsPastFiveRows);
        cut.Should().HaveCount(3);
        cut.Completion.Should().Be(RecordSetCompletion.RecordLimit);

        _ = await Reads().Query("SELECT 1 AS v");
        var clock = Stopwatch.StartNew();
        var large = await Reads().Query(ThirtyMillionRows);
        clock.Stop();
        Output.WriteLine($"30,000,000-row result bounded at 3 rows answered in {clock.ElapsedMilliseconds} ms");
        large.Should().HaveCount(3);
        large.Completion.Should().Be(RecordSetCompletion.RecordLimit);
        clock.ElapsedMilliseconds.Should().BeLessThan(1_000, "the command is cancelled at the bound, not drained");

        (await Reads().Query("SELECT 7 AS v")).Should().ContainSingle("the connection is usable after a cancelled read");
    }

    [Fact]
    public async Task An_untyped_and_a_typed_direct_read_stop_at_their_bound_without_draining_the_result()
    {
        RequireBackingStore();
        await using var host = await Boot();
        var data = host.Services.GetRequiredService<IDataService>();
        IDirectSession Reads() => data.Direct().Effect(DataOperationEffect.Read).WithMaxRows(3);
        _ = await Reads().Query("SELECT 1 AS v");

        var clock = Stopwatch.StartNew();
        var untyped = await Reads().Query(ThirtyMillionRows);
        var untypedMs = clock.ElapsedMilliseconds;
        clock.Restart();
        var typed = await Reads().Query<BigRow>(ThirtyMillionRows);
        var typedMs = clock.ElapsedMilliseconds;
        Output.WriteLine($"30,000,000 rows bounded at 3: untyped {untypedMs} ms, typed {typedMs} ms");

        untyped.Should().HaveCount(3);
        untyped.Completion.Should().Be(RecordSetCompletion.RecordLimit);
        typed.Should().HaveCount(3);
        typed.Completion.Should().Be(RecordSetCompletion.RecordLimit);
        untypedMs.Should().BeLessThan(1_000, "a read-only bounded read cancels its command");
        typedMs.Should().BeLessThan(1_000, "a read-only bounded read cancels its command");
    }
}

/// <summary>The Entity whose Direct source the bounded-read specs route through. It is declared outside the generic spec so its full name resolves to one type.</summary>
public sealed class DirectBoundProbe : Entity
{
    public string Name { get; set; } = "";
}
