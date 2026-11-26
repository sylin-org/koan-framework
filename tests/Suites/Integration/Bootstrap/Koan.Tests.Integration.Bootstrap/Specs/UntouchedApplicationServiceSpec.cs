using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using AwesomeAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Tests.Integration.Bootstrap.Specs;

/// <summary>
/// ARCH-0139: a host composed before any of an application assembly's code has run still discovers and registers that
/// assembly's registry descriptors during <c>AddKoan()</c>.
/// </summary>
public sealed class UntouchedApplicationServiceSpec
{
    private const string ApplicationAssembly = "Koan.Tests.Integration.Bootstrap.UntouchedApplication";
    private const string WorkerTypeName = ApplicationAssembly + ".UntouchedWorker";
    private const string KoanPrefix = "Koan.";
    private const string ApplicationFolder = "untouched-application";

    [Fact]
    public void A_host_composed_before_the_application_ran_registers_its_discovered_descriptors()
    {
        AssemblyLoadContext.Default.Assemblies
            .Any(assembly => assembly.GetName().Name == ApplicationAssembly)
            .Should().BeFalse("no code in the default context may have reached the application");
        var fresh = new FreshKoan(AppContext.BaseDirectory);
        try
        {
            var application = fresh.LoadFromAssemblyPath(
                Path.Combine(AppContext.BaseDirectory, ApplicationFolder, ApplicationAssembly + ".dll"));
            var core = fresh.LoadFromAssemblyName(new AssemblyName("Koan.Core"));
            var addKoan = core
                .GetType("Koan.Core.ServiceCollectionExtensions", throwOnError: true)!
                .GetMethod("AddKoan", [typeof(IServiceCollection)])!;
            var adapterContract = core
                .GetType("Koan.Core.Orchestration.Abstractions.IServiceDiscoveryAdapter", throwOnError: true)!;

            var builder = Host.CreateApplicationBuilder();
            addKoan.Invoke(null, [builder.Services]);

            builder.Services
                .Any(descriptor => descriptor.ServiceType == adapterContract
                                   && descriptor.ImplementationType?.FullName == WorkerTypeName
                                   && descriptor.ImplementationType.Assembly == application)
                .Should().BeTrue("composition registers the discovered descriptors of every active assembly, whatever code ran before it");
        }
        finally
        {
            fresh.Unload();
        }
    }

    private sealed class FreshKoan(string directory) : AssemblyLoadContext(nameof(FreshKoan), isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name is not { } name || !name.StartsWith(KoanPrefix, StringComparison.Ordinal)) return null;
            var path = Path.Combine(directory, name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }
}
