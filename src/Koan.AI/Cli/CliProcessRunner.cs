using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Koan.Core;

namespace Koan.AI.Cli;

/// <summary>
/// Process invocation specification for a sandboxed CLI AI adapter. Every non-null value in
/// <paramref name="EnvironmentVariables"/> is a secret of this run: it never leaves the run unredacted.
/// <paramref name="DeclaredEnvironment"/>, when given, is the child's whole environment before
/// <paramref name="EnvironmentVariables"/> is laid over it: nothing else of this process's environment reaches the child
/// (AI-0050). Null inherits this process's environment.
/// </summary>
public sealed record CliProcessRequest(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    string? StandardInput = null,
    IReadOnlyDictionary<string, string?>? EnvironmentVariables = null,
    TimeSpan? Timeout = null,
    IReadOnlyDictionary<string, string>? DeclaredEnvironment = null);

/// <summary>
/// How a CLI process ended: its exit code, its stderr, and its stdout when it failed, each bounded at
/// <see cref="Redactor.CaptureLimit"/> and redacted of the run's secrets before anything else sees them.
/// </summary>
/// <param name="Code">The exit code.</param>
/// <param name="Error">The captured stderr, bounded and redacted; null when there was none.</param>
/// <param name="Output">The captured stdout when the process failed, bounded and redacted; null otherwise.</param>
/// <param name="TimedOut">The run's timeout ended the process.</param>
public sealed record CliExit(int Code, string? Error, string? Output, bool TimedOut = false)
{
    /// <summary>The process exited with code 0 on its own.</summary>
    public bool Succeeded => Code == 0 && !TimedOut;
}

/// <summary>
/// Starts CLI processes (Ai§5 CLI sub-layer). Injectable, so a spec replays a recorded transcript of stdout lines and
/// an exit instead of running a real executable.
/// </summary>
public interface ICliProcessRunner
{
    /// <summary>Starts the process <paramref name="request"/> describes and hands back its stdout as a line source.</summary>
    /// <param name="request">What to run.</param>
    /// <param name="ct">Cancels the run: the process tree is killed and reads throw.</param>
    /// <exception cref="Win32Exception">The executable could not be started.</exception>
    Task<CliProcess> Start(CliProcessRequest request, CancellationToken ct = default);
}

/// <summary>
/// One running CLI process. Its stdout is <see cref="Output"/>, read line by line to its end (by
/// <see cref="Streaming.AiStreamReader"/> for a stream, or <see cref="ReadOutput"/> for a whole answer); then
/// <see cref="Exit"/> says how it ended. The run keeps a bounded copy of what it hands out, for a failed exit.
/// </summary>
public abstract class CliProcess : IAsyncDisposable
{
    // A little beyond the limit, so a secret that straddles the boundary is still matched whole before the cut.
    protected const int CaptureMargin = 256;

    private readonly string[] _secrets;
    private readonly CapturingReader _output;

    /// <summary>A run over <paramref name="output"/>, whose secrets are <paramref name="secrets"/>.</summary>
    /// <param name="output">The process's stdout.</param>
    /// <param name="secrets">Values that never leave the run unredacted: what the adapter passed in its environment.</param>
    protected CliProcess(TextReader output, IEnumerable<string?> secrets)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(secrets);
        _output = new CapturingReader(output, Redactor.CaptureLimit + CaptureMargin);
        _secrets = secrets.Where(static secret => !string.IsNullOrEmpty(secret)).Select(static secret => secret!).ToArray();
    }

    /// <summary>The process's stdout, as lines.</summary>
    public TextReader Output => _output;

    /// <summary><paramref name="text"/> with the run's secrets and anything key-shaped removed, bounded at
    /// <see cref="Redactor.CaptureLimit"/>: the form in which anything the process wrote may reach a message.</summary>
    public string? Redact(string? text) => Redactor.Redact(text, _secrets, Redactor.CaptureLimit);

    /// <summary>The rest of stdout, read to its end, as one text: a whole answer.</summary>
    public async Task<string> ReadOutput(CancellationToken ct = default)
    {
        var text = new StringBuilder();
        while (await _output.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (text.Length > 0) text.Append('\n');
            text.Append(line);
        }

        return text.ToString();
    }

    /// <summary>Reads what is left of stdout, waits for the process to end, and says how it ended.</summary>
    public async Task<CliExit> Exit(CancellationToken ct = default)
    {
        while (await _output.ReadLineAsync(ct).ConfigureAwait(false) is not null)
        {
        }

        var (code, error, timedOut) = await Finish(ct).ConfigureAwait(false);
        var failed = code != 0 || timedOut;
        return new CliExit(code, Redact(error), failed ? Redact(_output.Captured) : null, timedOut);
    }

    /// <summary>Waits for the process to end after its stdout ended: its exit code, its stderr as read (bounded by the
    /// implementation; this class redacts it), and whether its timeout ended it.</summary>
    protected abstract Task<(int Code, string? Error, bool TimedOut)> Finish(CancellationToken ct);

    /// <inheritdoc />
    public abstract ValueTask DisposeAsync();

    /// <summary>Passes lines through and keeps the first <c>limit</c> characters of them.</summary>
    private sealed class CapturingReader(TextReader inner, int limit) : TextReader
    {
        private readonly StringBuilder _captured = new();

        public string Captured => _captured.ToString();

        public override string? ReadLine() => Keep(inner.ReadLine());

        public override async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
            => Keep(await inner.ReadLineAsync(cancellationToken).ConfigureAwait(false));

        public override Task<string?> ReadLineAsync() => ReadLineAsync(CancellationToken.None).AsTask();

        private string? Keep(string? line)
        {
            if (line is not null && _captured.Length < limit)
            {
                if (_captured.Length > 0) _captured.Append('\n');
                _captured.Append(line, 0, Math.Min(line.Length, limit - _captured.Length));
            }

            return line;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) inner.Dispose();
            base.Dispose(disposing);
        }
    }
}

/// <summary>
/// The default <see cref="ICliProcessRunner"/>: a <see cref="Process"/> with UTF-8 stdio, the argument list preserved,
/// stdin written and closed, stderr read alongside and kept only up to the capture bound, and the process tree killed
/// when the run is cancelled, times out or is disposed before it ends.
/// </summary>
public sealed class SystemCliProcessRunner : ICliProcessRunner
{
    /// <summary>The one instance.</summary>
    public static SystemCliProcessRunner Instance { get; } = new();

    /// <inheritdoc />
    public async Task<CliProcess> Start(CliProcessRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.FileName);
        ct.ThrowIfCancellationRequested();

        var startInfo = new ProcessStartInfo
        {
            FileName = request.FileName,
            WorkingDirectory = string.IsNullOrWhiteSpace(request.WorkingDirectory) ? Path.GetTempPath() : request.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardInputEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (request.DeclaredEnvironment is { } declared)
        {
            startInfo.Environment.Clear();
            foreach (var (key, value) in declared) startInfo.Environment[key] = value;
        }

        foreach (var (key, value) in request.EnvironmentVariables ?? new Dictionary<string, string?>())
        {
            if (value is null) startInfo.Environment.Remove(key);
            else startInfo.Environment[key] = value;
        }

        var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new Win32Exception($"The CLI process '{request.FileName}' did not start.");
            }
        }
        catch
        {
            process.Dispose();
            throw;
        }

        var run = new SystemCliProcess(process, request, ct);
        try
        {
            if (!string.IsNullOrEmpty(request.StandardInput))
            {
                await process.StandardInput.WriteAsync(request.StandardInput.AsMemory(), run.Token).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(run.Token).ConfigureAwait(false);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The process ended before it read its input; its exit says why.
        }
        catch
        {
            await run.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return run;
    }

    private sealed class SystemCliProcess : CliProcess
    {
        private readonly Process _process;
        private readonly CancellationTokenSource _lifetime;
        private readonly CancellationTokenRegistration _kill;
        private readonly Task<string> _error;
        private readonly bool _hasTimeout;

        public SystemCliProcess(Process process, CliProcessRequest request, CancellationToken ct)
            : base(process.StandardOutput, request.EnvironmentVariables?.Values ?? [])
        {
            _process = process;
            _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
            if (request.Timeout is { } timeout && timeout > TimeSpan.Zero)
            {
                _hasTimeout = true;
                _lifetime.CancelAfter(timeout);
            }

            _kill = _lifetime.Token.Register(Kill);
            _error = ReadBounded(process.StandardError, Redactor.CaptureLimit + CaptureMargin);
        }

        public CancellationToken Token => _lifetime.Token;

        protected override async Task<(int Code, string? Error, bool TimedOut)> Finish(CancellationToken ct)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _lifetime.Token);
            try
            {
                await _process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && TimedOut)
            {
                await _process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            var error = await _error.ConfigureAwait(false);
            return (_process.ExitCode, error, TimedOut);
        }

        // The timeout fired: the lifetime was cancelled while the caller's own token was not.
        private bool TimedOut => _hasTimeout && _lifetime.IsCancellationRequested;

        private void Kill()
        {
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best effort: the process already ended or cannot be killed.
            }
        }

        // Drains stderr so the process never blocks on a full pipe, and keeps only the first `limit` characters.
        private static async Task<string> ReadBounded(StreamReader reader, int limit)
        {
            var kept = new StringBuilder();
            var buffer = new char[4096];
            try
            {
                int read;
                while ((read = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) > 0)
                {
                    if (kept.Length < limit) kept.Append(buffer, 0, Math.Min(read, limit - kept.Length));
                }
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
                // The process was killed and its pipe closed.
            }

            return kept.ToString();
        }

        public override async ValueTask DisposeAsync()
        {
            Kill();
            await _kill.DisposeAsync().ConfigureAwait(false);
            _lifetime.Dispose();
            try
            {
                await _error.ConfigureAwait(false);
            }
            catch
            {
                // Already observed or abandoned with the killed process.
            }

            _process.Dispose();
        }
    }
}
