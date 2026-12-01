using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Outbox;
using Koan.Testing.Integration;
using Koan.Tests.MultiNodeContention.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Koan.Tests.MultiNodeContention.Specs;

/// <summary>A ledger line every replica writes first. The index makes provisioning issue a CREATE INDEX as well.</summary>
public class ColdStartLedger : Entity
{
    public string Replica { get; set; } = "";

    [Index]
    public string Lane { get; set; } = "";
}

/// <summary>A second Entity type, so each replica provisions two tables at once rather than one.</summary>
public class ColdStartBadge : Entity
{
    public string Replica { get; set; } = "";

    public int Ordinal { get; set; }
}

/// <summary>
/// Four replicas that have never seen the database start at the same instant (one barrier) and then make first contact
/// with the same Entity types at the same instant (a second barrier), so every replica provisions the same tables and
/// indexes - its entity tables and <c>KoanOutboxEntry</c> - into one empty WAL file concurrently. Every replica must come
/// up and serve, and no replica may meet a DDL race (<c>table/index already exists</c>, a lock refusal) - neither thrown
/// to the caller nor logged by background work.
/// </summary>
public sealed class ConcurrentColdStartSpec
{
    private const string SharedLane = "cold-start";
    private const string WalJournal = "wal";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Four_replicas_released_together_onto_an_empty_wal_file_provision_the_schema_without_ddl_races()
    {
        using var store = SharedSqliteStore.Create();
        File.Exists(store.FilePath).Should().BeFalse("the replicas must meet an empty store, not one a previous run left");

        var failures = new StoreFailureLog();
        var replicas = new IntegrationHost[ReplicaSettings.ReplicaCount];
        // Composition (AddKoan) runs once per replica, one after another; only start-up and first contact race.
        for (var ordinal = 0; ordinal < replicas.Length; ordinal++)
            replicas[ordinal] = store.Replica(services => services.AddSingleton<ILoggerProvider>(failures)).Build();

        try
        {
            // Barrier 1: every host boots from the same instant, which races the replicas' start-up work (the store's
            // posture, each outbox sweeper's first sweep) against one another.
            var started = await Contention.ReleaseTogether(
                replicas.Length,
                ordinal => Contention.Capture(() => replicas[ordinal].StartAsync(Ct)),
                Ct);
            for (var ordinal = 0; ordinal < started.Length; ordinal++)
                started[ordinal].Should().BeNull(
                    $"{ReplicaSettings.ReplicaName(ordinal)} must start; it failed with {started[ordinal]}");

            // Barrier 2: every replica makes first contact from the same instant, so the entity tables' CREATE TABLE and
            // CREATE INDEX statements overlap however long each host took to boot.
            var outcomes = await Contention.ReleaseTogether(
                replicas.Length,
                ordinal => Contention.Capture(() => FirstContact(replicas[ordinal], ordinal)),
                Ct);
            for (var ordinal = 0; ordinal < outcomes.Length; ordinal++)
                outcomes[ordinal].Should().BeNull(
                    $"{ReplicaSettings.ReplicaName(ordinal)} must make first contact; it failed with {outcomes[ordinal]}");
            store.JournalMode().Should().BeEquivalentTo(WalJournal, "the replicas share one WAL database file");

            var names = Enumerable.Range(0, replicas.Length).Select(ReplicaSettings.ReplicaName).ToArray();
            foreach (var replica in replicas)
            {
                using var scope = replica.Enter();
                (await ColdStartLedger.All(Ct)).Select(static line => line.Replica).Should().BeEquivalentTo(names);
                (await ColdStartBadge.All(Ct)).Select(static badge => badge.Replica).Should().BeEquivalentTo(names);
                (await ColdStartLedger.Query(line => line.Lane == SharedLane, Ct)).Should().HaveCount(replicas.Length);
            }
        }
        finally
        {
            foreach (var replica in replicas) await replica.DisposeAsync();
        }

        // Read once every host has stopped: stopping awaits each sweeper's loop, so every failure background work
        // logged during the race has been collected by now.
        failures.Failures.Should().BeEmpty("no replica may log a SQLite failure while provisioning concurrently");
    }

    private static async Task FirstContact(IntegrationHost replica, int ordinal)
    {
        using var scope = replica.Enter();
        // The outbox table is provisioned inside the raced flow too, sharing the host's readiness single-flight with
        // its sweeper, so its CREATE TABLE and CREATE INDEX race the other replicas' from the same barrier.
        _ = await KoanOutboxEntry.All(Ct);
        var name = ReplicaSettings.ReplicaName(ordinal);
        await new ColdStartLedger { Replica = name, Lane = SharedLane }.Save(Ct);
        await new ColdStartBadge { Replica = name, Ordinal = ordinal }.Save(Ct);
        (await ColdStartLedger.Query(line => line.Replica == name, Ct)).Should().ContainSingle();
    }
}
