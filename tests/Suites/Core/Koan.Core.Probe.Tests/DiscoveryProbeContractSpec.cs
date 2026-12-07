using System.Reflection;
using Koan.Core.Routes;
using Koan.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Koan.Core.Probe.Tests;

/// <summary>
/// The probe contract of <see cref="AdapterConformance"/> on every discovery adapter that is not yet a node: asked
/// about a loopback port where nothing listens, each answers Unreachable within the time it was given, without a throw.
/// Each row is the adapter's own route form pointing at that port. A row leaves when its family rebuild makes the
/// adapter a node and its own test project derives the class (register R21).
/// </summary>
public sealed class DiscoveryProbeContractSpec
{
    public static TheoryData<string, string, string> Adapters() => new();

    [Fact(DisplayName = "all discovery adapters have graduated to node probes")]
    public void All_discovery_adapters_have_graduated_to_node_probes()
    {
        Assert.Empty(Adapters());
    }

    // A discovery adapter is built from configuration and a logger, as the host builds it.
    private static IAdapterProbe Create(string assembly, string adapter)
    {
        var type = Assembly.Load(assembly).GetType(adapter, throwOnError: true)!;
        var configuration = new ConfigurationBuilder().Build();
        var constructor = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .OrderByDescending(static candidate => candidate.GetParameters().Length)
            .First();
        var arguments = constructor.GetParameters().Select(parameter =>
            parameter.ParameterType == typeof(IConfiguration) ? configuration
            : parameter.ParameterType == typeof(ILogger) ? NullLogger.Instance
            : parameter.ParameterType.IsGenericType && parameter.ParameterType.GetGenericTypeDefinition() == typeof(ILogger<>)
                ? typeof(NullLogger<>).MakeGenericType(parameter.ParameterType.GetGenericArguments()[0])
                    .GetField(nameof(NullLogger<object>.Instance))!.GetValue(null)
            : parameter.HasDefaultValue ? parameter.DefaultValue
            : throw new InvalidOperationException($"{type.Name} takes {parameter.ParameterType.Name}, which this fixture does not supply."))
            .ToArray();
        return (IAdapterProbe)constructor.Invoke(arguments);
    }
}
