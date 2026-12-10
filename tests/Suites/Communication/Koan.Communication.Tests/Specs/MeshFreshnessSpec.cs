using System.Security.Cryptography;
using System.Text;
using Koan.Communication.Runtime;
using Koan.Core.Context;
using Koan.Core.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.Communication.Tests.Specs;

/// <summary>
/// Mesh integrity: a signed envelope is fresh and seen once (its send time and nonce are inside what the MAC covers), and
/// a Production host never puts a lane on a cross-process transport unsigned without consent.
/// </summary>
public sealed class MeshFreshnessSpec
{
    private const string Key = "mesh-secret-for-spec";
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly byte[] Envelope = "{\"order\":1}"u8.ToArray();

    [Fact]
    public void A_fresh_envelope_is_accepted_and_arrives_whole()
    {
        var time = new ManualTime(Start);
        var mesh = Mesh(time);

        var frame = mesh.Seal(Envelope);
        time.Advance(TimeSpan.FromMinutes(4));
        var opening = mesh.Open(frame, "binding-a");

        opening.Opened.Should().BeTrue();
        opening.Envelope.ToArray().Should().Equal(Envelope);
    }

    [Fact]
    public void A_replayed_envelope_is_refused_while_fan_out_to_another_binding_and_redelivery_after_failure_are_not()
    {
        var mesh = Mesh(new ManualTime(Start));
        var frame = mesh.Seal(Envelope);

        var first = mesh.Open(frame, "binding-a");
        var replay = mesh.Open(frame, "binding-a");
        var fanOut = mesh.Open(frame, "binding-b");

        first.Opened.Should().BeTrue();
        replay.Opened.Should().BeFalse();
        replay.Reason.Should().Contain("replay");
        fanOut.Opened.Should().BeTrue("the same publication reaches each binding once");

        mesh.Forget(first.Seen);
        mesh.Open(frame, "binding-a").Opened.Should().BeTrue("a delivery that failed is redelivered, not replayed");
    }

    [Fact]
    public void A_stale_or_future_envelope_is_refused_and_one_inside_the_tolerance_is_not()
    {
        var time = new ManualTime(Start);
        var mesh = Mesh(time);

        var old = mesh.Seal(Envelope);
        time.Advance(TimeSpan.FromMinutes(6));
        var stale = mesh.Open(old, "binding-a");

        time.Set(Start);
        var early = Mesh(new ManualTime(Start + TimeSpan.FromMinutes(6))).Seal(Envelope);
        var future = mesh.Open(early, "binding-a");

        stale.Opened.Should().BeFalse();
        stale.Reason.Should().Contain("send time");
        future.Opened.Should().BeFalse();
        future.Reason.Should().Contain("send time");
    }

    [Fact]
    public void An_envelope_whose_send_time_was_altered_no_longer_verifies()
    {
        var mesh = Mesh(new ManualTime(Start));
        var frame = mesh.Seal(Envelope).ToArray();

        frame[1 + 32 + 7] ^= 0x01;

        mesh.Open(frame, "binding-a").Opened.Should().BeFalse();
    }

    [Fact]
    public void A_signed_envelope_with_no_freshness_fields_is_refused_in_Production_and_accepted_with_one_warning_below_it()
    {
        var production = Mesh(new ManualTime(Start), "Production");
        var logs = new MeshSignatureSpec.Lines();
        var staging = Mesh(new ManualTime(Start), "Staging", logs);
        var legacy = Unstamped(Envelope);

        var refused = production.Open(legacy, "binding-a");
        var accepted = staging.Open(legacy, "binding-a");
        var again = staging.Open(legacy, "binding-a");

        refused.Opened.Should().BeFalse();
        refused.Reason.Should().Contain("no send time");
        accepted.Opened.Should().BeTrue();
        accepted.Envelope.ToArray().Should().Equal(Envelope);
        again.Opened.Should().BeTrue();
        logs.All.Should().ContainSingle(static line => line.Contains("no send time or nonce", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Production_host_with_a_cross_process_lane_and_no_mesh_key_refuses_to_start_without_consent()
    {
        var ct = TestContext.Current.CancellationToken;

        var start = () => StartProduction(new UnsignedBroadcastAdapter(), ct);

        var error = (await start.Should().ThrowAsync<Exception>()).Which;
        error.ToString().Should().Contain(AllowKey).And.Contain(MeshKey);
    }

    [Fact]
    public async Task A_Production_host_with_that_lane_starts_with_consent_and_warns_once_and_one_with_a_key_needs_none()
    {
        var ct = TestContext.Current.CancellationToken;
        var logs = new MeshSignatureSpec.Lines();
        await using (await StartProduction(new UnsignedBroadcastAdapter(), ct, consent: "true", logs: logs))
        {
            logs.All.Should().ContainSingle(static line => line.Contains("unsigned", StringComparison.Ordinal)
                                                           && line.Contains("explicit consent", StringComparison.Ordinal));
        }

        await using var keyed = await StartProduction(new UnsignedBroadcastAdapter(), ct, key: Key);
    }

    [Fact]
    public async Task A_Production_host_whose_communication_is_in_process_only_starts_with_no_key_and_no_consent()
    {
        var ct = TestContext.Current.CancellationToken;

        await using var host = await StartProduction(adapter: null, ct);
    }

    private const string MeshKey = "Koan:Communication:MeshKey";
    private const string AllowKey = "Koan:Communication:AllowUnsignedMesh";

    private static MeshSignature Mesh(TimeProvider time, string environment = "Test", ILogger? logger = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [MeshKey] = Key })
            .Build();
        return MeshSignature.Resolve(
            configuration,
            new SpecEnvironment { EnvironmentName = environment },
            logger ?? new MeshSignatureSpec.Lines(),
            time,
            TimeSpan.FromMinutes(5));
    }

    /// <summary>A frame of the earlier layout: version 1, the MAC over the envelope alone.</summary>
    private static byte[] Unstamped(byte[] envelope)
    {
        var frame = new byte[1 + 32 + envelope.Length];
        frame[0] = 1;
        envelope.CopyTo(frame, 1 + 32);
        HMACSHA256.HashData(Encoding.UTF8.GetBytes(Key), envelope, frame.AsSpan(1, 32));
        return frame;
    }

    private static Task<IntegrationHost> StartProduction(
        UnsignedBroadcastAdapter? adapter,
        CancellationToken ct,
        string? key = null,
        string? consent = null,
        MeshSignatureSpec.Lines? logs = null)
        => KoanIntegrationHost.Configure()
            .WithEnvironment("Production")
            .WithSetting(MeshKey, key)
            .WithSetting(AllowKey, consent)
            .WithSetting("Koan:Communication:FrameworkBroadcastsProvider", adapter is null ? null : UnsignedBroadcastAdapter.Id)
            .ConfigureServices(services =>
            {
                if (logs is not null) services.AddLogging(logging => logging.AddProvider(logs));
                services.AddKoan();
                if (adapter is not null) services.AddSingleton<ICommunicationAdapter>(adapter);
            })
            .Start(ct);

    private sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public override long GetTimestamp() => _now.UtcTicks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan by) => _now += by;

        public void Set(DateTimeOffset now) => _now = now;
    }

    private sealed class SpecEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "mesh-freshness-spec";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>A network broadcast carrier that gives no ingress trust of its own and delivers nothing.</summary>
    private sealed class UnsignedBroadcastAdapter : ICommunicationAdapter
    {
        public const string Id = "unsigned-broadcast";

        public CommunicationProfile Profile { get; } = new(
            Id,
            [CommunicationLane.FrameworkBroadcasts],
            CommunicationDeliveryAssurance.BestEffort,
            ContextIngressTrust.Unverified);

        public Task Open(CommunicationNames names, AdapterNode node, CancellationToken ct) => Task.CompletedTask;

        public Task Bind(BoundQueue queue, DeliverySink sink, CancellationToken ct) => Task.CompletedTask;

        public ValueTask Settle(Delivery delivery, Settlement settlement, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<CommunicationAdapterAcceptance> Publish(CommunicationAdapterPublication publication, CancellationToken ct)
            => ValueTask.FromResult(new CommunicationAdapterAcceptance(TargetGroups: null, SettlementObservable: false));

        public Task Close(CancellationToken ct) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
