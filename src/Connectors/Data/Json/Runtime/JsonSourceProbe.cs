using Koan.Core.Failures;
using Koan.Core.Routes;

namespace Koan.Data.Connector.Json.Runtime;

/// <summary>
/// Strictly read-only <see cref="IAdapterProbe"/> for a JSON data source directory: verifies directory readability (or
/// an accessible ancestor directory when awaiting managed provisioning) without creating directories or writing probe files.
/// </summary>
internal sealed class JsonSourceProbe : IAdapterProbe
{
    public static JsonSourceProbe Instance { get; } = new();

    private JsonSourceProbe() { }

    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(route))
        {
            return ValueTask.FromResult(ProbeResult.Failed(
                AdapterReason.NotConfigured,
                "JSON directory path is not configured.",
                "Configure Koan:Data:Json:DirectoryPath or the source's json:DirectoryPath."));
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(route);
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ValueTask.FromResult(ProbeResult.Failed(
                AdapterReason.Misconfigured,
                $"JSON directory path '{route}' is invalid: {error.Message}",
                "Configure a valid directory path for the JSON source."));
        }

        if (File.Exists(fullPath))
        {
            return ValueTask.FromResult(ProbeResult.Failed(
                AdapterReason.Misconfigured,
                $"JSON directory path '{fullPath}' points to an existing file.",
                "Configure DirectoryPath to a directory path."));
        }

        if (Directory.Exists(fullPath))
        {
            try
            {
                using var entries = Directory.EnumerateFileSystemEntries(fullPath).GetEnumerator();
                _ = entries.MoveNext();
                return ValueTask.FromResult(ProbeResult.Reached("The JSON directory is reachable."));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return ValueTask.FromResult(ProbeResult.Failed(
                    AdapterReason.Unreachable,
                    $"JSON directory '{fullPath}' cannot be read: {error.Message}",
                    "Ensure the JSON directory is readable by this process."));
            }
        }

        var ancestor = Path.GetDirectoryName(fullPath);
        while (!string.IsNullOrWhiteSpace(ancestor) && !Directory.Exists(ancestor))
        {
            if (File.Exists(ancestor))
            {
                return ValueTask.FromResult(ProbeResult.Failed(
                    AdapterReason.Unreachable,
                    $"JSON directory path '{fullPath}' cannot be reached beneath file '{ancestor}'.",
                    "Configure DirectoryPath beneath an accessible directory."));
            }
            ancestor = Path.GetDirectoryName(ancestor);
        }

        if (string.IsNullOrWhiteSpace(ancestor))
        {
            return ValueTask.FromResult(ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"No existing parent directory was found for JSON path '{fullPath}'.",
                "Create a parent directory or configure a valid DirectoryPath."));
        }

        try
        {
            using var entries = Directory.EnumerateFileSystemEntries(ancestor).GetEnumerator();
            _ = entries.MoveNext();
            return ValueTask.FromResult(ProbeResult.Reached("The JSON directory's ancestor is reachable."));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return ValueTask.FromResult(ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"JSON ancestor directory '{ancestor}' cannot be read: {error.Message}",
                "Ensure the JSON root or its parent directory is accessible."));
        }
    }
}
