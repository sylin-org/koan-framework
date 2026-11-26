using System.Collections.Concurrent;
using Koan.Canon;
using Koan.Communication;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Analytics;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Identity.Roles;
using Koan.Jobs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Tests.EntityLanguage;

[Collection("Multi-host isolation")]
public sealed class MultiHostIsolationSpec
{
    public sealed class IsolationNote : Entity, IAmbientExempt
    {
        public string Title { get; set; } = "";
    }

    public sealed record IsolationNoteEvent(string Source);

    public sealed class IsolationConfiguredEntity : Entity, IConfiguredEntity, IAmbientExempt
    {
        public static readonly ConcurrentQueue<(IServiceProvider? Host, string Source)> Observed = new();

        public string Name { get; set; } = "";

        public static void Configure()
        {
            IsolationConfiguredEntity.EventGateway.On<IsolationNoteEvent>((entity, occ, _) =>
            {
                Observed.Enqueue((AppHost.Current, $"{entity.Name}:{occ.Details?.Source}"));
                return Task.CompletedTask;
            });
            IsolationConfiguredEntity.Lifecycle.Emits(entity => new IsolationNoteEvent($"lifecycle:{entity.Name}"));
        }
    }

    public sealed class IsolationJob : Entity, IKoanJob<IsolationJob>, IAmbientExempt
    {
        public string Tag { get; set; } = "";

        public static Task Execute(IsolationJob job, JobContext ctx, CancellationToken ct) => Task.CompletedTask;
    }

    public sealed class IsolationCanon : CanonEntity, IAmbientExempt
    {
        [MatchKey]
        public string Code { get; set; } = "";
        public string Note { get; set; } = "";
        public bool ShouldRefuse { get; set; }
    }

    private sealed class StubAnalyticsEngine : IAnalyticsEngine
    {
        public string Name => "stub";
    }

    private static IHost BuildHost(Action<IServiceCollection>? configureKoan = null)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Koan:Environment"] = "Test",
            ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
            ["Koan:Jobs:Mode"] = "Inline",
            ["Koan:Jobs:EnableWorker"] = "false",
        });
        builder.Services.AddSingleton<IAnalyticsEngine>(new StubAnalyticsEngine());
        builder.Services.Configure<JobsOptions>(options =>
        {
            options.Mode = JobMode.Inline;
            options.EnableWorker = false;
        });
        builder.Services.AddKoan(() => configureKoan?.Invoke(builder.Services));
        return builder.Build();
    }

    [Fact]
    public async Task Two_independent_hosts_isolate_all_setup_registries_and_runtime_dispatch()
    {
        var hostAEvents = new ConcurrentQueue<string>();
        var hostBEvents = new ConcurrentQueue<string>();
        var hostACompleted = new ConcurrentQueue<string>();
        var hostBCompleted = new ConcurrentQueue<string>();
        var hostACanonCommitted = 0;
        var hostBCanonCommitted = 0;

        using var hostA = BuildHost(_ =>
        {
            Analytics.Question<IsolationNote, string>("host-a-only", q => q.Count());
            IsolationNote.EventGateway.On<IsolationNoteEvent>((_, occ, _) =>
            {
                hostAEvents.Enqueue(occ.Details!.Source);
                return Task.CompletedTask;
            });
            IsolationJob.Jobs
                .Schedule("sync", TimeSpan.FromSeconds(5))
                .OnCompleted(e => hostACompleted.Enqueue(e.Model!.Tag));
            IsolationCanon.Canon
                .OnIntake(c => c.Note = "intake-a")
                .OnRule(c => c.ShouldRefuse ? "refused-in-a" : null)
                .OnCommitted(_ => Interlocked.Increment(ref hostACanonCommitted));
            Entity.Role.MemberAdding(ctx => ValueTask.FromResult(
                ctx.Subject == "blocked-in-a"
                    ? RoleChangeDecision.Veto("veto.a", "Blocked in Host A.")
                    : RoleChangeDecision.Continue()));
        });

        using var hostB = BuildHost(_ =>
        {
            Analytics.Question<IsolationNote, string>("host-b-only", q => q.Count());
            IsolationNote.EventGateway.On<IsolationNoteEvent>((_, occ, _) =>
            {
                hostBEvents.Enqueue(occ.Details!.Source);
                return Task.CompletedTask;
            });
            // Same action name with a different cadence must succeed without cross-host conflict.
            IsolationJob.Jobs
                .Schedule("sync", TimeSpan.FromSeconds(30))
                .OnCompleted(e => hostBCompleted.Enqueue(e.Model!.Tag));
            IsolationCanon.Canon
                .OnIntake(c => c.Note = "intake-b")
                .OnCommitted(_ => Interlocked.Increment(ref hostBCanonCommitted));
        });

        await hostA.StartAsync();
        await hostB.StartAsync();

        try
        {
            // 1. AnalyticsCatalog + AnalyticsGapLog isolation
            using (AppHost.PushScope(hostA.Services))
            {
                AnalyticsCatalog.Names().Should().Contain("host-a-only").And.NotContain("host-b-only");
                AnalyticsCatalog.TryGet("host-b-only", out _).Should().BeFalse();

                var beforeGapsA = AnalyticsGapLog.TotalCount;
                FluentActions.Invoking(() => Analytics.Shape("missing-only-in-a"))
                    .Should().Throw<KeyNotFoundException>();
                AnalyticsGapLog.TotalCount.Should().Be(beforeGapsA + 1);
                AnalyticsGapLog.Recent(10).Select(g => g.Name).Should().Contain("missing-only-in-a");
            }

            using (AppHost.PushScope(hostB.Services))
            {
                AnalyticsCatalog.Names().Should().Contain("host-b-only").And.NotContain("host-a-only");
                AnalyticsCatalog.TryGet("host-a-only", out _).Should().BeFalse();
                AnalyticsGapLog.Recent(20).Select(g => g.Name).Should().NotContain("missing-only-in-a");
            }

            // 2. EventSubscriptionCatalog + lazy CommunicationHandlerCatalog isolation (including IConfiguredEntity)
            using (AppHost.PushScope(hostA.Services))
            {
                var noteA = await new IsolationNote { Title = "note-a" }.Save();
                var acceptanceA = await noteA.Events.Raise(new IsolationNoteEvent("from-a"));
                var settledA = await acceptanceA.WaitForSettlement();
                settledA.Delivered.Should().Be(1);
            }

            hostAEvents.Should().Equal("from-a");
            hostBEvents.Should().BeEmpty("Host A events must never invoke Host B subscribers");

            // Resetting Host A's EventGateway (including IConfiguredEntity subscriptions) must not remove Host B's subscriptions.
            using (AppHost.PushScope(hostA.Services))
            {
                IsolationNote.EventGateway.Reset();
                IsolationConfiguredEntity.EventGateway.Reset();

                var cfgAcceptanceA = await new IsolationConfiguredEntity { Name = "cfg-a" }.Events.Raise(new IsolationNoteEvent("direct-cfg-a"));
                (await cfgAcceptanceA.WaitForSettlement()).Delivered.Should().Be(0);
            }

            using (AppHost.PushScope(hostB.Services))
            {
                var noteB = await new IsolationNote { Title = "note-b" }.Save();
                var acceptanceB = await noteB.Events.Raise(new IsolationNoteEvent("from-b"));
                var settledB = await acceptanceB.WaitForSettlement();
                settledB.Delivered.Should().Be(1);

                var configuredB = new IsolationConfiguredEntity { Name = "cfg-b" };
                var cfgAcceptance = await configuredB.Events.Raise(new IsolationNoteEvent("direct-cfg-b"));
                (await cfgAcceptance.WaitForSettlement()).Delivered.Should().Be(1);
            }

            hostBEvents.Should().Equal("from-b");
            hostAEvents.Should().Equal("from-a");

            // 3. JobScheduleCatalog + JobEventCatalog isolation
            using (AppHost.PushScope(hostA.Services))
            {
                var handleA = await new IsolationJob { Tag = "job-a" }.Job.Submit();
                var outcomeA = await handleA.Completion(TimeSpan.FromSeconds(5));
                outcomeA.Succeeded.Should().BeTrue();
            }

            hostACompleted.Should().Equal("job-a");
            hostBCompleted.Should().BeEmpty();

            using (AppHost.PushScope(hostB.Services))
            {
                var handleB = await new IsolationJob { Tag = "job-b" }.Job.Submit();
                var outcomeB = await handleB.Completion(TimeSpan.FromSeconds(5));
                outcomeB.Succeeded.Should().BeTrue();
            }

            hostBCompleted.Should().Equal("job-b");
            hostACompleted.Should().Equal("job-a");

            // 4. CanonGatewayCatalog isolation
            var canonResultA = await new IsolationCanon { Code = "iso-a", ShouldRefuse = true }.Canonize(hostA.Services);
            canonResultA.Outcome.Should().Be(CanonizationOutcome.Parked);
            canonResultA.Canonical.Note.Should().Be("intake-a");
            Volatile.Read(ref hostACanonCommitted).Should().Be(0);
            Volatile.Read(ref hostBCanonCommitted).Should().Be(0);

            var canonResultB = await new IsolationCanon { Code = "iso-b", ShouldRefuse = true }.Canonize(hostB.Services);
            canonResultB.Outcome.Should().Be(CanonizationOutcome.Canonized);
            canonResultB.Canonical.Note.Should().Be("intake-b");
            Volatile.Read(ref hostBCanonCommitted).Should().Be(1);
            Volatile.Read(ref hostACanonCommitted).Should().Be(0);

            // 5. RoleEventCatalog isolation
            using (AppHost.PushScope(hostA.Services))
            {
                var rolesA = hostA.Services.GetRequiredService<RoleCollection>();
                await rolesA.Define("role:iso", "Isolation");
                await FluentActions.Awaiting(() => rolesA.Add("role:iso", "blocked-in-a"))
                    .Should().ThrowAsync<UnauthorizedAccessException>();
            }

            using (AppHost.PushScope(hostB.Services))
            {
                var rolesB = hostB.Services.GetRequiredService<RoleCollection>();
                await rolesB.Define("role:iso", "Isolation");
                var member = await rolesB.Add("role:iso", "blocked-in-a");
                member.PersonId.Should().Be("blocked-in-a");
            }
        }
        finally
        {
            await hostB.StopAsync();
            await hostA.StopAsync();
        }
    }
}

[CollectionDefinition("Multi-host isolation", DisableParallelization = true)]
public sealed class MultiHostIsolationCollection;
