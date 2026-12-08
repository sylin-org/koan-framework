using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Semantics;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tests.Integration.Bootstrap.Specs;

/// <summary>
/// ARCH-0079 integration spec for the SECOND fail-loud source in <see cref="AppBootstrapper"/> — the
/// manifest-invoker (Track F · fail-fast.json, AppBootstrapper.RunManifestLoader). The initializer-loop
/// source is covered by <see cref="FailLoudBootSpec"/>; this spec proves the manifest-invoker:
/// (c) refuses to start the host with a <see cref="KoanBootException"/> whose <c>Phase</c> starts with
///     <c>manifest-invoker</c> when the per-assembly loader threw, and
/// (j) UNWRAPS a <see cref="TargetInvocationException"/> so the recorded / thrown inner cause is the REAL
///     error — never the reflection wrapper's "Exception has been thrown by the target of an invocation"
///     placeholder, and
/// (d) when the host configuration asks for a lenient boot (<c>Koan:Boot:Lenient</c>, or its alias spelling
///     <c>KOAN_BOOT_LENIENT</c>), lets the host start while recording the failure into the registry summary's
///     MODULES-FAILED channel with a <c>manifest-invoker</c> phase.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the loader replacement:</b> the real per-assembly loader (<c>RegistryManifestLoader.PopulateFromAssembly</c>)
/// is source-generated and swallows every reflection failure internally, so no fixture assembly can make it
/// throw. The spec replaces ONLY the inner loader call for the one collection it composes
/// (<c>SemanticCompositionSession.ManifestLoader</c>); the production unwrap / record wrapper around it and the
/// per-host start gate stay in force and are the behaviour under test. A composition that replaces the loader
/// computes its own assembly closure, so no other host sees the planted failure.
/// </para>
/// </remarks>
[Collection(FailLoudBootCollection.Name)]
public sealed class ManifestInvokerFailLoudBootSpec
{
    private readonly ITestOutputHelper _output;

    public ManifestInvokerFailLoudBootSpec(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public async Task Throwing_manifest_invoker_fails_boot_and_unwraps_TargetInvocationException()
    {
        var invoked = 0;

        // The replacement stands in for the reflected PopulateFromAssembly call. Wrapping the real cause in a
        // TargetInvocationException reproduces exactly what method.Invoke(...) raises in production, so the
        // unwrap branch (var actual = (ex as TargetInvocationException)?.InnerException ?? ex) is exercised.
        var sentinel = new ManifestBoomException();
        Action<Assembly> loader = _ =>
        {
            Interlocked.Increment(ref invoked);
            throw new TargetInvocationException(sentinel);
        };

        var act = () => KoanIntegrationHost.Configure()
            .ConfigureServices(services => ComposeWith(services, loader))
            .Start();

        var ex = (await act.Should().ThrowAsync<KoanBootException>()).Which;

        // (c) The manifest-invoker is the fail source — phase NAMES it (and the assembly being scanned).
        ex.Phase.Should().StartWith("manifest-invoker");

        // (j) The reflection wrapper MUST be unwrapped: the inner cause and message are the real fault,
        // not "Exception has been thrown by the target of an invocation."
        ex.InnerException.Should().BeSameAs(sentinel);
        ex.InnerException.Should().NotBeOfType<TargetInvocationException>();
        ex.Message.Should().Contain(ManifestBoomException.Sentinel);
        ex.Message.Should().NotContain("target of an invocation");
        ex.Message.Should().Contain("Koan:Boot:Lenient");

        // Non-vacuity guard: the seam actually ran (otherwise this would be a false pass where the
        // throwing branch was never reached).
        invoked.Should().BeGreaterThan(0);
    }

    [Theory]
    [InlineData("Koan:Boot:Lenient", "true")]
    [InlineData("KOAN_BOOT_LENIENT", "1")]
    public async Task Lenient_boot_records_manifest_invoker_failure_in_registry_summary(string key, string value)
    {
        var invoked = 0;
        var sentinel = new ManifestBoomException();
        Action<Assembly> loader = _ =>
        {
            Interlocked.Increment(ref invoked);
            throw new TargetInvocationException(sentinel);
        };

        // (d) With a lenient host configuration the manifest-invoker failure must NOT stop the host...
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting(key, value)
            .ConfigureServices(services => ComposeWith(services, loader))
            .Start();

        host.Services.Should().NotBeNull();
        invoked.Should().BeGreaterThan(0);

        // ...and the failure must surface in this host's registry summary (MODULES-FAILED channel) with a
        // manifest-invoker phase and the UNWRAPPED inner error message.
        host.Services.GetRequiredService<KoanBootstrapSnapshot>().Registry.ModuleFailures.Should()
            .Contain(f => f.Phase.StartsWith(KoanBootException.ManifestInvokerPhase)
                          && f.Error == ManifestBoomException.Sentinel);
    }

    [Fact]
    public async Task A_replaced_loader_failure_stays_with_the_host_that_composed_it()
    {
        Action<Assembly> loader = _ => throw new TargetInvocationException(new ManifestBoomException());

        await using var failing = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Boot:Lenient", "true")
            .ConfigureServices(services => ComposeWith(services, loader))
            .Start();
        await using var clean = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .Start();

        failing.Services.GetRequiredService<KoanBootstrapSnapshot>().ManifestFailures.Should().NotBeEmpty();
        clean.Services.GetRequiredService<KoanBootstrapSnapshot>().ManifestFailures.Should().BeEmpty();
    }

    private static void ComposeWith(IServiceCollection services, Action<Assembly> loader)
    {
        SemanticCompositionSession.GetOrCreate(services).ManifestLoader = loader;
        services.AddKoan();
    }

    /// <summary>Distinctive inner cause so the unwrap assertions cannot accidentally pass on the
    /// reflection wrapper's generic message.</summary>
    private sealed class ManifestBoomException : Exception
    {
        public const string Sentinel = "fail-loud manifest-invoker test: per-assembly loader intentionally exploded";

        public ManifestBoomException() : base(Sentinel) { }
    }
}
