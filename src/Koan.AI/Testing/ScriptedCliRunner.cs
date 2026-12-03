using System.Collections.Concurrent;
using Koan.AI.Cli;

namespace Koan.AI.Testing;

/// <summary>What a scripted CLI run answers: its stdout (one line per event), its exit code and its stderr.</summary>
/// <param name="ExitCode">The exit code.</param>
/// <param name="StandardOutput">The stdout, split into lines as the process would write them.</param>
/// <param name="StandardError">The stderr, as written; the run bounds and redacts it as a real one does.</param>
public sealed record CliScript(int ExitCode, string StandardOutput, string StandardError = "");

/// <summary>
/// An <see cref="ICliProcessRunner"/> that runs nothing: each start replays the <see cref="CliScript"/> its script
/// returns for the request, through the same <see cref="CliProcess"/> a real run uses, so capture bounds and redaction
/// hold. Register it as the host's <see cref="ICliProcessRunner"/>, or hand it to a CLI adapter, and no real executable
/// ever runs. The script sees the request at start, while the run's sandbox still holds its files.
/// </summary>
/// <param name="script">The answer to each request.</param>
public sealed class ScriptedCliRunner(Func<CliProcessRequest, CliScript> script) : ICliProcessRunner
{
    private readonly ConcurrentQueue<CliProcessRequest> _requests = new();

    /// <summary>A runner that answers every request with <paramref name="answer"/>.</summary>
    public ScriptedCliRunner(CliScript answer) : this(_ => answer)
    {
    }

    /// <summary>Every request started, in order.</summary>
    public IReadOnlyList<CliProcessRequest> Requests => _requests.ToArray();

    /// <inheritdoc />
    public Task<CliProcess> Start(CliProcessRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        _requests.Enqueue(request);
        return Task.FromResult<CliProcess>(new Replay(script(request), request));
    }

    private sealed class Replay(CliScript answer, CliProcessRequest request)
        : CliProcess(new StringReader(answer.StandardOutput), request.EnvironmentVariables?.Values ?? [])
    {
        protected override Task<(int Code, string? Error, bool TimedOut)> Finish(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<(int, string?, bool)>((answer.ExitCode, answer.StandardError, false));
        }

        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
