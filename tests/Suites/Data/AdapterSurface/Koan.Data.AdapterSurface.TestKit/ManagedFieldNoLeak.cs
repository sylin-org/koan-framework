using Koan.Data.Abstractions.Failures;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Model;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>
/// Cross-adapter ORACLE for the managed-field isolation seam (DATA-0105 §3b, the tenancy substrate; ARCH-0079).
/// Declares a GENERIC (non-tenant) Logical scope dimension (realized as the managed field <c>__koan_mfnl</c>) and proves, through the real adapter, that the
/// invisible discriminator the framework injects into the persisted record and filters on actually isolates:
/// reads, the get-by-id IDOR defence, the conflict-aware write verify (no cross-scope row takeover), a scoped batch
/// delete naming another scope's id, and scoped explicit deletion. An adapter passes this iff it supports <see cref="DataCapabilities.RowScoped"/> AND its write
/// (conflict-aware upsert) + read (managed-field pushdown) honour the scope — the exact contract the tenant
/// <c>AssertNoTenantLeak</c> rides. Generic so the seam is validated independent of the tenancy module.
/// </summary>
public static class ManagedFieldNoLeak
{
    private static readonly AsyncLocal<string?> _scope = new();

    public sealed class ScopedDoc : Entity { public string Title { get; set; } = ""; }

    private static IDisposable Scope(string id)
    {
        var prev = _scope.Value;
        _scope.Value = id;
        return new Pop(() => _scope.Value = prev);
    }

    private sealed class Pop(Action undo) : IDisposable { public void Dispose() => undo(); }

    private const string Dimension = "mfnl";

    /// <summary>Declares the Logical scope dimension while the owning host is composing.</summary>
    public static void Declare() => ConformanceScope.Logical(Dimension, static () => _scope.Value, static type => type == typeof(ScopedDoc));

    /// <summary>
    /// Relational stores wipe by scope: no scope bound sees every row (the host path is unfiltered), and a scoped
    /// <c>RemoveAll</c> removes only that scope's rows, never an unscoped truncate.
    /// </summary>
    public static async Task AssertHostSeesAllAndScopedRemoveAll()
    {
        try
        {
            using var _part = EntityContext.Partition("mfnl-" + Guid.CreateVersion7().ToString("n"));

            ScopedDoc a, b;
            using (Scope("A")) a = await new ScopedDoc { Title = "a" }.Save();
            using (Scope("B")) b = await new ScopedDoc { Title = "b" }.Save();

            (await ScopedDoc.All()).Select(d => d.Id).Should().BeEquivalentTo(new[] { a.Id, b.Id });

            using (Scope("A")) await ScopedDoc.RemoveAll();
            using (Scope("A")) (await ScopedDoc.All()).Should().BeEmpty();
            using (Scope("B")) (await ScopedDoc.All()).Select(d => d.Id).Should().Equal(b.Id);
        }
        finally
        {
            _scope.Value = null;
        }
    }

    /// <summary>Runs the no-leak matrix against the host that already consumed <see cref="Declare"/>.</summary>
    public static async Task AssertNoLeak()
    {
        Koan.Core.Hosting.App.AppHost.Current!.GetService(typeof(Koan.Core.Scope.ScopePlan))
            .Should().BeOfType<Koan.Core.Scope.ScopePlan>().Which.For(typeof(ScopedDoc)).Dimensions
            .Should().ContainSingle(dimension => dimension.Id == Dimension && dimension.Grade == Koan.Core.Scope.IsolationGrade.Logical,
                "the shared host must declare its scope dimension inside AddKoan(...) composition");
        try
        {
            using var _part = EntityContext.Partition("mfnl-" + Guid.CreateVersion7().ToString("n"));

            ScopedDoc a, b;
            using (Scope("A")) a = await new ScopedDoc { Title = "a" }.Save();
            using (Scope("B")) b = await new ScopedDoc { Title = "b" }.Save();

            // Read isolation.
            using (Scope("A")) (await ScopedDoc.All()).Select(d => d.Id).Should().Equal(a.Id);
            using (Scope("B")) (await ScopedDoc.All()).Select(d => d.Id).Should().Equal(b.Id);

            // get-by-id IDOR.
            using (Scope("A")) (await ScopedDoc.Get(b.Id)).Should().BeNull();
            using (Scope("B")) (await ScopedDoc.Get(a.Id)).Should().BeNull();

            // Conflict-aware write verify — A cannot take over B's row by id.
            using (Scope("A"))
            {
                var act = async () => await new ScopedDoc { Id = b.Id, Title = "hijack" }.Save();
                await act.Should().ThrowAsync<CrossScopeWriteException>();
            }
            using (Scope("B")) (await ScopedDoc.Get(b.Id))!.Title.Should().Be("b");

            // Scoped batch delete (DATA-0124) — A's batch naming B's id deletes only A's row; B's id is reported
            // Missing, exactly as the single scoped Delete reports false, and B's row survives.
            ScopedDoc a2;
            using (Scope("A")) a2 = await new ScopedDoc { Title = "a2" }.Save();
            using (Scope("A"))
            {
                var batch = await ScopedDoc.Batch().Delete(b.Id).Delete(a2.Id).Save();
                batch.Deleted.Should().Be(1, "a scoped batch deletes only the caller's own row");
                if (batch.HasCompleteItemOutcomes)
                    batch.Items.Select(item => item.Outcome).Should().Equal(BatchItemOutcome.Missing, BatchItemOutcome.Applied);
            }
            using (Scope("B")) (await ScopedDoc.Get(b.Id))!.Title.Should().Be("b");
            using (Scope("A")) (await ScopedDoc.All()).Select(d => d.Id).Should().Equal(a.Id);

            // Scoped explicit delete. G-09 proves isolation; provider-bounded mass deletion is a separate B/P claim.
            using (Scope("A")) await a.Remove();
            using (Scope("A")) (await ScopedDoc.All()).Should().BeEmpty();
            using (Scope("B")) (await ScopedDoc.All()).Select(d => d.Id).Should().Equal(b.Id);
        }
        finally
        {
            _scope.Value = null;
        }
    }
}
