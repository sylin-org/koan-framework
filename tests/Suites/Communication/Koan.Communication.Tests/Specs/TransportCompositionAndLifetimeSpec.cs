using Koan.Communication.Tests.Support;
using Koan.Core.Diagnostics;
using Microsoft.Extensions.Options;
using static Koan.Communication.AdapterSurface.Support.TransportReceiverFixtures;
using Koan.Communication.AdapterSurface.Support;

namespace Koan.Communication.Tests.Specs;

public sealed class TransportCompositionAndLifetimeSpec
{
    [Fact]
    public async Task Invalid_local_bounds_fail_during_host_start_with_the_named_option()
    {
        var ct = TestContext.Current.CancellationToken;
        var state = new TransportTestState();

        var action = () => CommunicationTestHost.Start(
            state,
            ct,
            services => services.Configure<CommunicationOptions>(options => options.InProcessBacklogBytes = 0));

        var error = (await action.Should().ThrowAsync<OptionsValidationException>()).Which;
        error.Message.Should().Contain(nameof(CommunicationOptions.InProcessBacklogBytes));
    }
}
