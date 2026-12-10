using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core.Context;
using Koan.Data.Core;
using Koan.Tenancy.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tenancy.Tests;

/// <summary>
/// A peer's carried tenant is admitted only when it exists here: a tenant id with a <see cref="TenantRecord"/> and the
/// explicit host token are admitted; a phantom id is refused with a typed error that never names it, at the composed
/// registry and therefore before the communication ingress restores anything. A host-trusted local hop pays nothing.
/// </summary>
public sealed class TenantContextCarrierAdmissionSpec(ClosedTenancyHost closed)
{
    private static readonly IKoanContextCarrier Carrier = new TenantContextCarrier();

    [Fact]
    public async Task A_tenant_with_a_registry_row_is_admitted()
    {
        closed.Runtime.BindHost();
        var tenant = await new TenantRecord { Name = "Admitted" }.Save(TestContext.Current.CancellationToken);

        var admit = async () => await Carrier.Admit("v1:id:" + tenant.Id, TestContext.Current.CancellationToken);

        await admit.Should().NotThrowAsync();
    }

    [Fact]
    public async Task The_explicit_host_token_is_admitted()
    {
        closed.Runtime.BindHost();

        var admit = async () => await Carrier.Admit("v1:host", TestContext.Current.CancellationToken);

        await admit.Should().NotThrowAsync();
    }

    [Fact]
    public async Task A_tenant_id_with_no_registry_row_is_refused_without_naming_it()
    {
        closed.Runtime.BindHost();
        var phantom = "phantom-" + Guid.CreateVersion7().ToString("n");

        var admit = async () => await Carrier.Admit("v1:id:" + phantom, TestContext.Current.CancellationToken);

        var failure = (await admit.Should().ThrowAsync<KoanContextCarrierException>()).Which;
        failure.Failure.Should().Be(KoanContextCarrierException.FailureKind.AdmissionRefused);
        failure.AxisKeys.Should().Equal("koan:tenant");
        failure.Message.Should().NotContain(phantom);
        Tenant.Current.Should().BeNull();
    }

    [Fact]
    public async Task The_composed_registry_refuses_a_phantom_tenant_from_an_authenticated_peer()
    {
        closed.Runtime.BindHost();
        var registry = closed.Runtime.Services.GetRequiredService<KoanContextCarrierRegistry>();
        var phantom = "phantom-" + Guid.CreateVersion7().ToString("n");
        var bag = new Dictionary<string, string>(StringComparer.Ordinal) { ["koan:tenant"] = "v1:id:" + phantom };

        var admit = async () => await registry.Admit(
            bag,
            ContextIngressTrust.Authenticated,
            TestContext.Current.CancellationToken);

        (await admit.Should().ThrowAsync<KoanContextCarrierException>())
            .Which.Failure.Should().Be(KoanContextCarrierException.FailureKind.AdmissionRefused);

        // A host-trusted local hop (jobs, outbox, cache) is not admitted: it restores what this host captured.
        await registry.Admit(bag, ContextIngressTrust.HostTrusted, TestContext.Current.CancellationToken);
    }
}
