using System.Diagnostics;
using System.Text;

namespace Koan.Web.WellKnown.Tests;

/// <summary>
/// Runs a JavaScript module with the Node.js found on <c>PATH</c>, reading stdout and stderr concurrently so a chatty
/// script cannot deadlock the pipe, and killing the process tree when the timeout elapses.
/// </summary>
internal static class NodeScript
{
    public sealed record Result(int ExitCode, string StdOut, string StdErr, bool TimedOut);

    /// <summary>The absolute path of the <c>node</c> executable on <c>PATH</c>, or <c>null</c> when none is installed.</summary>
    public static string? Locate()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var name = OperatingSystem.IsWindows() ? "node.exe" : "node";
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate;
            try
            {
                candidate = Path.Combine(directory.Trim('"'), name);
            }
            catch (ArgumentException)
            {
                continue;
            }

            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static async Task<Result> Run(string nodePath, string workingDirectory, string scriptFile, TimeSpan timeout, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = nodePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        startInfo.ArgumentList.Add(scriptFile);

        using var process = new Process { StartInfo = startInfo };
        process.Start();

        var stdOutTask = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stdErrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            timedOut = true;
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException or NotSupportedException)
            {
                // Already exited, or exiting while the tree is walked; report the timeout with captured output.
            }

            await process.WaitForExitAsync(CancellationToken.None);
        }

        var stdOut = await stdOutTask;
        var stdErr = await stdErrTask;
        return new Result(timedOut ? -1 : process.ExitCode, stdOut, stdErr, timedOut);
    }
}
