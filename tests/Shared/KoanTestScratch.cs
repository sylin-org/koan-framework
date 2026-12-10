using System.Reflection;
using System.Runtime.CompilerServices;

namespace Koan.Testing.Shared;

/// <summary>
/// A test process keeps its temporary files inside its own checkout. Before any test code runs, the process's temp
/// directory becomes the project's scratch folder under the git-ignored <c>artifacts/tests</c> tree (the build stamps the
/// path as assembly metadata), so <c>Path.GetTempPath()</c> in a spec, a fixture, the framework or a child process lands
/// there and never in the machine's temp directory. The folder is emptied at start: what a run leaves behind is removed
/// by the next run, and removing the checkout removes all of it.
/// </summary>
internal static class KoanTestScratch
{
    [ModuleInitializer]
    internal static void Redirect()
    {
        var scratch = typeof(KoanTestScratch).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(static metadata => metadata.Key == nameof(KoanTestScratch))?.Value;
        if (string.IsNullOrWhiteSpace(scratch)) return;
        scratch = Path.TrimEndingDirectorySeparator(scratch) + Path.DirectorySeparatorChar;

        // A process a spec starts from this same assembly (a contender, a second replica) inherits the folder and shares
        // its parent's files: only the first process empties it.
        if (string.Equals(Environment.GetEnvironmentVariable("TMP"), scratch, StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // A file still held from an earlier run stays; the rest of the folder is reused.
        }

        Directory.CreateDirectory(scratch);

        // A project a spec scaffolds here (a package consumer, a probe app) must build as it would in the machine's temp
        // directory: on its own, not as part of this repository. These stop MSBuild and the analyzers walking up into it.
        foreach (var boundary in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
            File.WriteAllText(Path.Combine(scratch, boundary), "<Project />");
        File.WriteAllText(Path.Combine(scratch, ".editorconfig"), "root = true\n");

        foreach (var variable in new[] { "TMP", "TEMP", "TMPDIR" })
            Environment.SetEnvironmentVariable(variable, scratch);
    }
}
