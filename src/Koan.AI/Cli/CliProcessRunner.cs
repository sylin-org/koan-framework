using System.Diagnostics;
using System.Text;

namespace Koan.AI.Cli;

/// <summary>
/// Process invocation specification for a sandboxed CLI AI adapter.
/// </summary>
public sealed record CliProcessRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    string? StandardInput = null,
    IReadOnlyDictionary<string, string?>? EnvironmentVariables = null,
    TimeSpan? Timeout = null);

/// <summary>
/// Captured output of a completed CLI process invocation.
/// </summary>
public sealed record CliProcessResult(
    int ExitCode,
    string StandardOutput,
    string StandardError);

/// <summary>
/// Abstraction for executing external CLI tools. Injectable for deterministic unit and conformance tests.
/// </summary>
public interface ICliProcessRunner
{
    Task<CliProcessResult> Run(CliProcessRequest request, CancellationToken ct = default);
}

/// <summary>
/// Default <see cref="ICliProcessRunner"/> backed by <see cref="Process"/> with UTF-8 stdio,
/// argument list preservation, stdin streaming + EOF close, and process-tree cancellation kill.
/// </summary>
public sealed class SystemCliProcessRunner : ICliProcessRunner
{
    public static SystemCliProcessRunner Instance { get; } = new();

    public async Task<CliProcessResult> Run(CliProcessRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FileName);

        var workingDir = string.IsNullOrWhiteSpace(request.WorkingDirectory)
            ? Path.GetTempPath()
            : request.WorkingDirectory;

        var startInfo = new ProcessStartInfo
        {
            FileName = request.FileName,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in request.Arguments)
        {
            startInfo.ArgumentList.Add(arg);
        }

        if (request.EnvironmentVariables is { Count: > 0 })
        {
            foreach (var (key, value) in request.EnvironmentVariables)
            {
                if (value is null)
                {
                    startInfo.Environment.Remove(key);
                }
                else
                {
                    startInfo.Environment[key] = value;
                }
            }
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start CLI process '{request.FileName}'.");
        }

        using var timeoutCts = request.Timeout is { } timeout && timeout > TimeSpan.Zero
            ? CancellationTokenSource.CreateLinkedTokenSource(ct)
            : null;
        if (timeoutCts is not null && request.Timeout is { } positiveTimeout)
        {
            timeoutCts.CancelAfter(positiveTimeout);
        }

        var effectiveToken = timeoutCts?.Token ?? ct;
        using var killRegistration = effectiveToken.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // Best-effort cleanup when process already exited or cannot be killed.
            }
        });

        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(effectiveToken);
            var stderrTask = process.StandardError.ReadToEndAsync(effectiveToken);

            try
            {
                if (!string.IsNullOrEmpty(request.StandardInput))
                {
                    await process.StandardInput.WriteAsync(request.StandardInput.AsMemory(), effectiveToken)
                        .ConfigureAwait(false);
                    await process.StandardInput.FlushAsync(effectiveToken).ConfigureAwait(false);
                }
            }
            finally
            {
                process.StandardInput.Close();
            }

            await process.WaitForExitAsync(effectiveToken).ConfigureAwait(false);

            var stdout = await stdoutTask.ConfigureAwait(false);
            var stderr = await stderrTask.ConfigureAwait(false);

            return new CliProcessResult(process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts is { IsCancellationRequested: true })
        {
            throw new TimeoutException($"CLI process '{request.FileName}' timed out after {request.Timeout}.");
        }
    }
}
