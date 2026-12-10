using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Koan.Testing.Shared;

/// <summary>
/// A test process never writes to the machine's temp directory. Before any test code runs, the process's temp directory
/// becomes <c>&lt;repo&gt;/.ignored/test-temp/&lt;assembly&gt;-&lt;pid&gt;/</c> (the repository root is the folder holding
/// <c>Koan.sln</c>), so <c>Path.GetTempPath()</c> in a spec, a fixture, the framework or a child process lands there.
/// The folder is removed when the process exits; folders of processes that no longer run (a crashed or killed earlier
/// run) are removed when the next process starts.
/// </summary>
internal static class KoanTestScratch
{
    private const string Container = "test-temp";

    [ModuleInitializer]
    internal static void Redirect()
    {
        try
        {
            var root = FindRepositoryRoot();
            if (root is null) return;

            var container = Path.Combine(root, ".ignored", Container) + Path.DirectorySeparatorChar;

            // A process a spec starts from a test (a contender, a second replica) inherits its parent's folder and shares it:
            // only the process that created the folder removes it.
            var inherited = Environment.GetEnvironmentVariable("TMP");
            if (inherited is not null && inherited.StartsWith(container, StringComparison.OrdinalIgnoreCase)) return;

            Directory.CreateDirectory(container);
            RemoveAbandoned(container);

            var name = typeof(KoanTestScratch).Assembly.GetName().Name ?? "test";
            var scratch = Path.Combine(container, $"{name}-{Environment.ProcessId}") + Path.DirectorySeparatorChar;
            if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
            Directory.CreateDirectory(scratch);

            // A project a spec scaffolds here (a package consumer, a probe app) must build as it would in the machine's temp
            // directory: on its own, not as part of this repository. These stop MSBuild and the analyzers walking up into it.
            foreach (var boundary in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" })
                File.WriteAllText(Path.Combine(scratch, boundary), "<Project />");
            File.WriteAllText(Path.Combine(scratch, ".editorconfig"), "root = true\n");

            foreach (var variable in new[] { "TMP", "TEMP", "TMPDIR" })
                Environment.SetEnvironmentVariable(variable, scratch);

            AppDomain.CurrentDomain.ProcessExit += (_, _) => Remove(scratch);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Best effort: without a scratch folder the process keeps the machine's temp directory.
        }
    }

    private static string? FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "Koan.sln"))) return directory.FullName;
        return null;
    }

    private static void RemoveAbandoned(string container)
    {
        foreach (var folder in Directory.EnumerateDirectories(container))
        {
            var name = Path.GetFileName(folder);
            var dash = name.LastIndexOf('-');
            if (dash < 0 || !int.TryParse(name.AsSpan(dash + 1), out var pid) || IsRunning(pid)) continue;
            Remove(folder);
        }
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static void Remove(string folder)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }
}
