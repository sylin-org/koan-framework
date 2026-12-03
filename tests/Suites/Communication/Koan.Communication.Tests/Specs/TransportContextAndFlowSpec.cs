using Koan.Communication.Tests.Support;
using Koan.Core.Scope;
using Koan.Data.Core;
using Koan.Tenancy;
using static Koan.Communication.AdapterSurface.Support.TransportReceiverFixtures;
using Koan.Communication.AdapterSurface.Support;

namespace Koan.Communication.Tests.Specs;

public sealed class TransportContextAndFlowSpec
{
    [Fact]
    public async Task A_provider_declared_payload_limit_rejects_an_oversized_snapshot_before_publication()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();
        var limited = new LimitedAdapter(maxPayloadBytes: 1024);
        await using var host = await CommunicationTestHost.Start(
            state,
            ct,
            services =>
            {
                services.AddSingleton<ICommunicationAdapter>(limited);
                services.Configure<CommunicationOptions>(options => options.TransportProvider = "limited");
            });
        using var hostScope = AppHost.PushScope(host.Services);

        var fits = await new BlockingOrder { Name = "small" }.Transport.Send(ct);
        var action = () => new BlockingOrder { Name = new string('x', 2048) }.Transport.Send(ct);
        var error = (await action.Should().ThrowAsync<TransportException>()).Which;

        fits.Accepted.Should().Be(1);
        error.Failure.Should().Be(TransportException.FailureKind.PayloadTooLarge);
        error.Message.Should().Contain("1024-byte transport limit").And.Contain("'limited'");
        error.Acceptance.Enumerated.Should().Be(1);
        error.Acceptance.Accepted.Should().Be(0);
        error.Acceptance.Rejected.Should().Be(1);
        limited.PublishCount.Should().Be(1);
    }
}
