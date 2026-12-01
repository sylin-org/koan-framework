using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;

namespace Koan.Benchmarks.Harness;

/// <summary>
/// The machine and runtime a run measured. The host name is deliberately not recorded: summaries are meant to be
/// published, and the processor, OS and runtime are what make two summaries comparable.
/// </summary>
internal sealed record RunEnvironment(
    string Processor,
    int LogicalProcessors,
    string Architecture,
    long? AvailableMemoryBytes,
    string OperatingSystem,
    string Runtime,
    string RuntimeIdentifier,
    string BuildConfiguration,
    bool ServerGc,
    string GcLatencyMode)
{
    public bool IsReleaseBuild => string.Equals(BuildConfiguration, "Release", StringComparison.OrdinalIgnoreCase);

    public static RunEnvironment Capture()
    {
        var memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return new RunEnvironment(
            ProcessorName(),
            Environment.ProcessorCount,
            RuntimeInformation.ProcessArchitecture.ToString(),
            memory > 0 ? memory : null,
            RuntimeInformation.OSDescription,
            RuntimeInformation.FrameworkDescription,
            RuntimeInformation.RuntimeIdentifier,
            typeof(RunEnvironment).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "unknown",
            GCSettings.IsServerGC,
            GCSettings.LatencyMode.ToString());
    }

    private static string ProcessorName()
    {
        // Linux names the model; Windows exposes the family/model identifier without reading the registry.
        const string cpuInfo = "/proc/cpuinfo";
        try
        {
            if (File.Exists(cpuInfo))
            {
                foreach (var line in File.ReadLines(cpuInfo))
                {
                    if (!line.StartsWith("model name", StringComparison.Ordinal)) continue;
                    var colon = line.IndexOf(':');
                    if (colon >= 0) return line[(colon + 1)..].Trim();
                }
            }
        }
        catch (IOException)
        {
            // Fall through to the environment.
        }
        catch (UnauthorizedAccessException)
        {
            // Fall through to the environment.
        }

        return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") is { Length: > 0 } identifier
            ? identifier
            : "unknown";
    }
}
