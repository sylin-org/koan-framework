using System.ComponentModel;
using System.Globalization;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.Core.Failures;
using Koan.Core.Routes;

namespace Koan.AI.Cli;

/// <summary>
/// The CLI sub-layer's base (Ai§5): process hosting through an <see cref="ICliProcessRunner"/>, the attachment
/// sandbox, executable resolution and the readiness probe over the adapter's <see cref="CliProfile"/>, and the one
/// way a run's failure becomes core's <see cref="AdapterFailureException"/>. A CLI adapter supplies its argv, its
/// output vocabulary and its profile. Prompts are the layer's (<see cref="Adapters.AiTranscript"/>,
/// <see cref="Adapters.AiInstructed"/>); a CLI spells tool calls with the instructed envelope, so the base declares no
/// <see cref="IToolCalls"/>, and streams only where its adapter implements <see cref="IChatStream"/>.
/// </summary>
public abstract class CliAdapterBase : IChat, IAdapterProbe
{
    /// <summary>A CLI adapter for <paramref name="runner"/>, or the system's processes when null.</summary>
    protected CliAdapterBase(ICliProcessRunner? runner = null)
        => Runner = runner ?? SystemCliProcessRunner.Instance;

    /// <summary>How many CLI processes a source runs at once: the profile's <see cref="AiProfile.MaxConcurrent"/>,
    /// which the layer's gate holds (Ai§5 T5).</summary>
    protected const int MaxConcurrentProcesses = 2;

    public abstract string Id { get; }
    public abstract string Name { get; }
    public virtual string Type => Id;
    public virtual IAiModelManager? ModelManager => null;
    public abstract AiProfile Ai { get; }

    /// <summary>Starts the adapter's processes.</summary>
    protected ICliProcessRunner Runner { get; }

    /// <summary>Where the vendor installs the executable and what shows it is signed in.</summary>
    protected abstract CliProfile Cli { get; }

    /// <summary>The environment the adapter passes every child (a configured key, say); null when none. Its values
    /// are the run's secrets: they reach no message unredacted.</summary>
    protected virtual IReadOnlyDictionary<string, string?>? ChildEnvironment => null;

    /// <summary>What the CLI's native failure codes mean (Ai§3 Failure): the codes its error events and results carry,
    /// and its exit codes. A code the map does not know is <see cref="AdapterFailureKind.Unknown"/>.</summary>
    protected virtual FailureMap Failures => NoCodes;

    private static readonly FailureMap NoCodes = new();

    /// <summary><paramref name="profile"/> with <paramref name="model"/> as the chat default, when one is configured: a
    /// CLI has no model route, so its catalog is that default.</summary>
    protected static AiProfile WithChatModel(AiProfile profile, string? model)
        => string.IsNullOrWhiteSpace(model)
            ? profile
            : profile with { DefaultModels = new Dictionary<AiVerb, string> { [AiVerb.Chat] = model.Trim() } };

    /// <summary>Whether the CLI at <paramref name="route"/> (its executable) is installed, answers and is signed in,
    /// with no model call (<see cref="CliReadinessProbe.Probe"/>), at reach. Signed out answers Unauthenticated, so a
    /// configured API key still lets the node serve.</summary>
    public virtual ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        => CliReadinessProbe.Probe(Runner, route, Cli, ChildEnvironment, ct);

    /// <summary>Whether the CLI at <paramref name="route"/> is installed and signed in, from what the machine shows
    /// (<see cref="CliReadinessProbe.Check"/>): compose's answer, which starts no process. A configured API key does
    /// not sign the CLI in.</summary>
    protected internal virtual ProbeResult Check(string route) => CliReadinessProbe.Check(route, Cli);

    public async Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var sandbox = new CliAttachmentSandbox(AiMedia.FromChatRequest(request));
        var response = await ExecuteCli(request, sandbox, ct).ConfigureAwait(false);
        return response with { AdapterId = response.AdapterId ?? Id };
    }

    /// <summary>Runs one chat request in <paramref name="sandbox"/>, where its attachments are files.</summary>
    protected abstract Task<AiChatResponse> ExecuteCli(AiChatRequest request, CliAttachmentSandbox sandbox, CancellationToken ct);

    // A CLI source has one route: the executable.
    private string Executable => Ai.Routes.Count > 0 ? Ai.Routes[0] : "";

    /// <summary>The executable the profile's route names, searched also where the vendor installs it.</summary>
    protected virtual CliExecutableResolution? Resolve()
        => CliExecutableResolver.Resolve(Executable, Cli.SearchDirectories);

    /// <summary>Starts the CLI with <paramref name="arguments"/> in <paramref name="workingDirectory"/>, writing
    /// <paramref name="input"/> to its stdin and passing <see cref="ChildEnvironment"/>. An executable that is not found
    /// or does not start is <see cref="AdapterFailureKind.Unreachable"/>.</summary>
    protected async Task<CliProcess> Start(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        string? input,
        TimeSpan timeout,
        CancellationToken ct)
    {
        var resolution = Resolve() ?? throw new AdapterFailureException(
            AdapterFailureKind.Unreachable,
            nativeCode: null,
            retrySafe: false,
            $"AI CLI '{Id}': the executable '{Executable}' was not found. Install it and put it on PATH, or configure its executable.",
            nodeId: AiFailure.NodeIdOf(Id));

        var request = CliExecutableResolver.BuildRequest(resolution, arguments, workingDirectory, input, ChildEnvironment, timeout);
        try
        {
            return await Runner.Start(request, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (error is Win32Exception or IOException or InvalidOperationException)
        {
            throw new AdapterFailureException(
                AdapterFailureKind.Unreachable,
                nativeCode: null,
                retrySafe: false,
                $"AI CLI '{Id}': '{resolution.ResolvedToolPath}' did not start. Check that it runs from this host.",
                innerException: error,
                nodeId: AiFailure.NodeIdOf(Id));
        }
    }

    /// <summary>The failure a run that did not succeed stands for: a timeout is <see cref="AdapterFailureKind.Timeout"/>;
    /// an exit code means what <see cref="Failures"/> says. The message carries the redacted, bounded stderr (or
    /// stdout when there was none).</summary>
    protected AdapterFailureException Failed(CliExit exit)
    {
        ArgumentNullException.ThrowIfNull(exit);
        var code = exit.Code.ToString(CultureInfo.InvariantCulture);
        var meaning = exit.TimedOut ? AdapterFailureKind.Timeout : Failures.Classify(exit.Code);
        var what = exit.TimedOut ? "did not finish in the time it was given" : $"exited with code {code}";
        var detail = exit.Error ?? exit.Output;
        return new AdapterFailureException(
            meaning,
            code,
            meaning.Kind.IsTransient(),
            $"AI CLI '{Id}' {what}{(detail is null ? "." : $": {detail}")}",
            nodeId: AiFailure.NodeIdOf(Id));
    }

    /// <summary>The failure the CLI reported in its own output: <paramref name="nativeCode"/> means what
    /// <see cref="Failures"/> says, and <paramref name="detail"/> is redacted by <paramref name="process"/>.</summary>
    protected AdapterFailureException Failed(CliProcess process, string? nativeCode, string? detail)
    {
        ArgumentNullException.ThrowIfNull(process);
        var meaning = Failures.Classify(nativeCode);
        var said = process.Redact(detail);
        return new AdapterFailureException(
            meaning,
            nativeCode,
            meaning.Kind.IsTransient(),
            $"AI CLI '{Id}' reported a failure{(nativeCode is null ? "" : $" ({nativeCode})")}{(said is null ? "." : $": {said}")}",
            nodeId: AiFailure.NodeIdOf(Id));
    }

    protected static bool TryDetectImageFormat(byte[] bytes, string? filePath, out ImageFormat format)
    {
        if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            format = ImageFormat.Png;
            return true;
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            format = ImageFormat.Jpeg;
            return true;
        }

        if (bytes.Length >= 12 &&
            bytes[0] == (byte)'R' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F' && bytes[3] == (byte)'F' &&
            bytes[8] == (byte)'W' && bytes[9] == (byte)'E' && bytes[10] == (byte)'B' && bytes[11] == (byte)'P')
        {
            format = ImageFormat.WebP;
            return true;
        }

        var ext = Path.GetExtension(filePath ?? string.Empty);
        if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase))
        {
            format = ImageFormat.Png;
            return true;
        }

        if (ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            format = ImageFormat.Jpeg;
            return true;
        }

        if (ext.Equals(".webp", StringComparison.OrdinalIgnoreCase))
        {
            format = ImageFormat.WebP;
            return true;
        }

        format = ImageFormat.Png;
        return false;
    }
}
