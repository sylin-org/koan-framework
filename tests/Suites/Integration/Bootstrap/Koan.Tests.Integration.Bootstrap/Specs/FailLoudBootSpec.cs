using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Koan.Core.Diagnostics;
using Koan.Core.Infrastructure;
using Xunit;

namespace Koan.Tests.Integration.Bootstrap.Specs;

/// <summary>
/// ARCH-0079 integration spec for the Track F fail-loud boot policy (fail-fast.json).
/// Proves through real <c>AddKoan()</c> reflective discovery that a broken module registration:
/// (a) crashes the host with a <see cref="KoanBootException"/> that NAMES the module, and
/// (b) remains fail-closed when the host configuration asks for a lenient boot (<c>Koan:Boot:Lenient</c>), because
/// leniency admits only a manifest-loader failure, never a rejected constitution.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a gated fake:</b> <see cref="ThrowingBootModule"/> is a real <see cref="KoanModule"/>
/// in this test assembly, so <c>RegistryManifestLoader</c> discovers it for every <c>AddKoan()</c>
/// in the process. It is a no-op unless the host it composes was armed: the arming spec registers a
/// <see cref="ThrowingBootProbe"/> in that host's services, and the module throws only there and records
/// its run on that probe. Boots of other specs, in parallel, compose no probe and never see it.
/// </para>
/// </remarks>
public sealed class FailLoudBootSpec
{
    private readonly ITestOutputHelper _output;

    public FailLoudBootSpec(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void Throwing_module_fails_boot_with_KoanBootException_naming_the_module()
    {
        var probe = new ThrowingBootProbe();

        // AddKoan() drives real reflective discovery; the discovered throwing initializer must abort
        // boot with a KoanBootException — NOT be silently swallowed.
        var act = () => KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddSingleton(probe).AddKoan())
            .Build();

        var ex = act.Should().Throw<KoanBootException>()
            .Which;

        // The exception is the boot-time diagnostic channel: it MUST name the failing module.
        ex.Module.Should().Be<ThrowingBootModule>();
        ex.Message.Should().Contain(typeof(ThrowingBootModule).FullName);
        ex.Phase.Should().Be("register");
        ex.InnerException.Should().BeOfType<ThrowingBootModule.BootBoomException>();
        ex.Fact.Code.Should().Be(Constants.Diagnostics.Codes.ModuleRejected);
        ex.Fact.Subject.Should().Be(typeof(ThrowingBootModule).FullName);
        ex.Fact.Summary.Should().NotContain("intentionally exploded",
            "the machine fact must not copy arbitrary exception text");

        // (g) The other diagnostic fields carry the provenance an operator needs: which assembly declared
        // the broken module, its version, and how to recover: a rejected constitution has no lenient escape hatch.
        var declaringAssembly = typeof(ThrowingBootModule).Assembly.GetName();
        ex.Assembly.Should().Be(declaringAssembly.Name);
        ex.Version.Should().NotBeNullOrWhiteSpace();
        ex.Version.Should().NotBe("unknown");
        ex.Message.Should().Contain(declaringAssembly.Name);
        ex.Message.Should().Contain("always fails closed");
        ex.Message.Should().NotContain("Koan:Boot:Lenient");

        // The fake actually ran (guards against a vacuous pass where discovery never reached it).
        probe.WasInvoked.Should().BeTrue();
    }

    [Fact]
    public async Task Clean_boot_records_no_module_failures()
    {
        // (l) Pins the no-false-positive direction: a normal boot (the throwing fake left DISARMED) must
        // leave the MODULES-FAILED channel empty — the fail-loud machinery must not invent failures.
        // Intentionally NOT armed: this host composes no probe, so ThrowingBootModule stays dormant.
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .Start();

        host.Services.Should().NotBeNull();

        var bootstrap = host.Services.GetRequiredService<KoanBootstrapSnapshot>();
        bootstrap.Registry.ModuleFailures.Should().BeEmpty();
        bootstrap.ManifestFailures.Should().BeEmpty();
    }

    [Fact]
    public void Lenient_manifest_policy_cannot_continue_a_rejected_constitution()
    {
        var probe = new ThrowingBootProbe();

        var act = () => KoanIntegrationHost.Configure()
            .WithSetting("Koan:Boot:Lenient", "true")
            .ConfigureServices(services => services.AddSingleton(probe).AddKoan())
            .Build();

        // A rejected constitution has no host to render a boot report, so the exception is the evidence: it names
        // the module, the phase, and carries the same rejection fact the runtime projections would.
        var ex = act.Should().Throw<KoanBootException>().Which;
        ex.Phase.Should().Be("register");
        ex.Module.Should().Be<ThrowingBootModule>();
        ex.Fact.Code.Should().Be(Constants.Diagnostics.Codes.ModuleRejected);
        ex.Fact.Subject.Should().Be(typeof(ThrowingBootModule).FullName);
        probe.WasInvoked.Should().BeTrue();
    }
}

/// <summary>
/// Arms <see cref="ThrowingBootModule"/> for the one host whose services it is registered in, and records that
/// the module ran there.
/// </summary>
public sealed class ThrowingBootProbe
{
    private int _invoked;

    public bool WasInvoked => Volatile.Read(ref _invoked) != 0;

    internal void Invoked() => Interlocked.Exchange(ref _invoked, 1);
}

/// <summary>
/// A discoverable <see cref="KoanModule"/> that throws in a host armed with a <see cref="ThrowingBootProbe"/>.
/// Every other host composes no probe, so the module is a no-op there.
/// </summary>
public sealed class ThrowingBootModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        var probe = services
            .Where(static descriptor => descriptor.ServiceType == typeof(ThrowingBootProbe))
            .Select(static descriptor => descriptor.ImplementationInstance)
            .OfType<ThrowingBootProbe>()
            .FirstOrDefault();
        if (probe is null) return; // dormant for every unrelated boot
        probe.Invoked();
        throw new BootBoomException();
    }

    public sealed class BootBoomException : Exception
    {
        public BootBoomException() : base("fail-loud boot test: module initializer intentionally exploded") { }
    }
}
