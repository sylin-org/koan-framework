using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Abstractions.Failures;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.InMemory.Tests.Specs.Isolation;

/// <summary>
/// ARCH-0103 P2 (the `KeyValueStore` family base) — InMemory now realizes <b>Shared</b> mode: it announces
/// <c>DataCaps.Isolation.RowScoped</c>, write-stamps the framework-managed discriminator into its object-graph sidecar,
/// guards a cross-scope write, and evaluates the managed read-filter via the hybrid evaluator. Proven through a real
/// <c>AddKoan()</c> boot by the cross-adapter <see cref="ManagedFieldNoLeak"/> oracle (read isolation · get-by-id IDOR ·
/// cross-scope write-reject · scoped RemoveAll) — the SAME matrix the relational reference passes.
///
/// <para>Before P2 InMemory did not declare <c>RowScoped</c>, so a managed-scoped entity routed to it failed closed at
/// the facade gate; this spec was RED and is now GREEN. Container mode (per ambient partition) is proven separately by
/// <c>InMemoryPartitionSpec</c>; Database mode (per routed source) by <c>InMemoryDatabaseRoutingSpec</c>.</para>
/// </summary>
public sealed class InMemoryManagedFieldNoLeakSpec(InMemoryFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<InMemoryFixture>(fixture, output)
{
    private static readonly AsyncLocal<string?> Owner = new();

    private sealed class ContestedRecord : Entity
    {
        public string Content { get; set; } = "";
    }

    [Fact(DisplayName = "InMemory: a managed scope isolates reads · IDOR · cross-scope write · RemoveAll (Shared mode)")]
    public async Task InMemory_realizes_shared_mode()
    {
        RequireBackingStore();
        await using var host = await Boot(ManagedFieldNoLeak.Declare);

        // The generic, tenancy-independent managed-field oracle: registers __scope, runs the full no-leak matrix against
        // whatever adapter the ambient host resolves (here InMemory), and resets the registry on exit.
        await ManagedFieldNoLeak.AssertNoLeak();
    }

    [Fact]
    public async Task Default_and_explicit_bindings_compete_for_one_shared_row_without_taking_it_over()
    {
        RequireBackingStore();
        await using var host = await Boot(() => ConformanceScope.Logical(
            "contested", () => Owner.Value, type => type == typeof(ContestedRecord)));
        using var partition = Lease(NewPartition("competing-record-writers"));
        var ct = TestContext.Current.CancellationToken;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var defaultWriter = Attempt("default", explicitAdapter: false);
        var explicitWriter = Attempt("explicit", explicitAdapter: true);
        release.SetResult();
        var results = await Task.WhenAll(defaultWriter, explicitWriter);

        ReferenceEquals(results[0].Repository, results[1].Repository).Should().BeFalse();
        results.Count(result => result.Won).Should().Be(1);
        var loser = results.Single(result => !result.Won);
        var winner = results.Single(result => result.Won);
        try
        {
            Owner.Value = loser.Owner;
            (await ContestedRecord.Get("contested", ct)).Should().BeNull();
            (await ContestedRecord.Get(loser.Owner, ct))!.Content.Should().Be(loser.Owner);
            Owner.Value = winner.Owner;
            (await ContestedRecord.Get("contested", ct))!.Content.Should().Be(winner.Owner);
        }
        finally { Owner.Value = null; }

        async Task<(string Owner, bool Won, IDataRepository<ContestedRecord, string> Repository)> Attempt(
            string owner, bool explicitAdapter)
        {
            using var route = explicitAdapter ? EntityContext.Adapter("inmemory") : null;
            Owner.Value = owner;
            var repo = host.Services.GetRequiredService<IDataService>().GetRepository<ContestedRecord, string>();
            try
            {
                await new ContestedRecord { Id = owner, Content = owner }.Save(ct);
                await release.Task.WaitAsync(ct);
                await new ContestedRecord { Id = "contested", Content = owner }.Save(ct);
                return (owner, true, repo);
            }
            catch (CrossScopeWriteException) { return (owner, false, repo); }
            finally { Owner.Value = null; }
        }
    }
}
