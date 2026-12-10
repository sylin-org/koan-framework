using System.ComponentModel;
using System.Globalization;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.AI.Routing;
using Koan.Core;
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
    /// <summary>A CLI adapter for <paramref name="runner"/>, or the system's processes when null, reading its sign-in
    /// under <paramref name="home"/> (the host's <see cref="AiCliOptions.Home"/>), or the process's own home when
    /// null.</summary>
    protected CliAdapterBase(ICliProcessRunner? runner = null, string? home = null)
    {
        Runner = runner ?? SystemCliProcessRunner.Instance;
        Home = string.IsNullOrWhiteSpace(home) ? AiCliOptions.ProcessHome : home.Trim();
    }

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

    /// <summary>The home this adapter's CLI reads its sign-in under and writes its files to: a <c>~</c> in its
    /// <see cref="CliProfile"/> stands for it, and a child is started with it as its home.</summary>
    protected string Home { get; }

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

    /// <summary>The model name passed in argv. The adapter name and "default" leave selection to the CLI.</summary>
    protected string? CliModel(string? requested)
        => requested?.Trim() is { Length: > 0 } model &&
           !model.Equals("default", StringComparison.OrdinalIgnoreCase) &&
           !model.Equals(Id, StringComparison.OrdinalIgnoreCase)
            ? model
            : null;

    /// <summary>Whether the CLI at <paramref name="route"/> (its executable) is installed, answers and is signed in,
    /// with no model call (<see cref="CliReadinessProbe.Probe"/>), at reach. A signed-out CLI answers Unauthenticated.</summary>
    public virtual ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        => CliReadinessProbe.Probe(Runner, route, Cli, ProcessEnvironment, Home, ct);

    /// <summary>Whether the CLI at <paramref name="route"/> is installed and signed in, from what the machine shows
    /// (<see cref="CliReadinessProbe.Check"/>): compose's answer, which starts no process. A configured API key does
    /// not sign the CLI in.</summary>
    protected internal virtual ProbeResult Check(string route) => CliReadinessProbe.Check(route, Cli, Home);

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
        => CliExecutableResolver.Resolve(Executable, Cli.SearchDirectories, Home);

    /// <summary>
    /// AI-0050: the variables a CLI child takes from this process, by name, and nothing else of its environment. The
    /// executable search path and what the OS needs to start a program; the home a CLI reads its sign-in under
    /// (<see cref="CliProfile.AuthFiles"/> are under <c>~</c>), with the per-user application data a CLI installed by npm
    /// reads on Windows; temp; locale; and the network's proxy and CA settings. A vendor key reaches a child only
    /// through its adapter's <see cref="ChildEnvironment"/>, from configuration.
    /// </summary>
    internal static IReadOnlyList<string> InheritedVariables { get; } = OperatingSystem.IsWindows()
        ?
        [
            "PATH", "PATHEXT", "SystemRoot", "SystemDrive", "windir", "ComSpec", "OS", "PROCESSOR_ARCHITECTURE",
            "NUMBER_OF_PROCESSORS", "ProgramFiles", "ProgramFiles(x86)", "ProgramData",
            "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA", "TEMP", "TMP",
            "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "NODE_EXTRA_CA_CERTS", "SSL_CERT_FILE"
        ]
        :
        [
            "PATH", "HOME", "USER", "LOGNAME", "TMPDIR", "LANG", "LC_ALL", "LC_CTYPE",
            "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "no_proxy",
            "NODE_EXTRA_CA_CERTS", "SSL_CERT_FILE"
        ];

    /// <summary>
    /// AI-0050: the environment every CLI child starts with, assembled here only: each of
    /// <see cref="InheritedVariables"/> that <paramref name="read"/> (this process's environment, in a host) has a value
    /// for. The run's secrets and its home are laid over it when the child starts.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> DeclaredEnvironment(Func<string, string?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var environment = new Dictionary<string, string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var name in InheritedVariables)
        {
            if (read(name) is { Length: > 0 } value) environment[name] = value;
        }

        return environment;
    }

    /// <summary>
    /// AI-0050: the consent a CLI adapter's options give to take a prompt a remote caller wrote
    /// (<see cref="AiProfile.CallerPrompts"/>): <c>&lt;section&gt;:AllowCallerPrompts</c>, off in every environment.
    /// </summary>
    /// <param name="executable">The CLI, as its users know it (<c>claude</c>).</param>
    /// <param name="section">The adapter's options section (<c>Koan:Ai:AnthropicCli</c>).</param>
    /// <param name="consent">The options' <c>AllowCallerPrompts</c>.</param>
    protected static KoanMagic CallerPromptsConsent(string executable, string section, bool consent)
        => new(
            Capability: $"a remote caller's prompt to the locally installed '{executable}' CLI",
            Risk: $"'{executable}' is a program that can read files and run tools on this host, so a prompt a caller wrote " +
                  "becomes that caller's instruction to it.",
            Remedy: $"set {section}:{AiCallerReach.Setting}=true",
            Consent: consent);

    /// <summary>
    /// AI-0050: the refusal of <paramref name="verb"/>, which runs the CLI with write access or with its prompts
    /// disabled, when the adapter's options have not consented through <paramref name="setting"/>.
    /// </summary>
    protected AdapterFailureException WriteAccessRefused(string verb, string setting)
        => new(
            AdapterFailureKind.Forbidden,
            nativeCode: null,
            retrySafe: false,
            $"AI CLI '{Id}' runs {verb} with write access and its prompts disabled, which this host has not consented to. " +
            $"Set {setting}=true to allow it; a caller's prompt never reaches it.",
            nodeId: AiFailure.NodeIdOf(Id));

    // What every child is started with: the adapter's environment, and the home when it is not the process's own, so
    // the CLI reads the sign-in this adapter checked.
    private IReadOnlyDictionary<string, string?>? ProcessEnvironment
    {
        get
        {
            if (PathsEqual(Home, AiCliOptions.ProcessHome)) return ChildEnvironment;

            var environment = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (ChildEnvironment is not null)
            {
                foreach (var (key, value) in ChildEnvironment) environment[key] = value;
            }

            environment["HOME"] = Home;
            if (OperatingSystem.IsWindows()) environment["USERPROFILE"] = Home;
            return environment;
        }
    }

    private static bool PathsEqual(string left, string right)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(left),
            Path.TrimEndingDirectorySeparator(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Starts the CLI with <paramref name="arguments"/> in <paramref name="workingDirectory"/>, writing
    /// <paramref name="input"/> to its stdin and passing <see cref="ChildEnvironment"/> (and <see cref="Home"/> when it
    /// is not the process's own). An executable that is not found
    /// or does not start is <see cref="AdapterFailureKind.Unreachable"/>.</summary>
    protected async Task<CliProcess> Start(
        IReadOnlyList<string> arguments,
        string workingDirectory,
        string? input,
        TimeSpan timeout,
        CancellationToken ct)
    {
        CliExecutableResolution? found;
        try
        {
            found = Resolve();
        }
        catch (InvalidOperationException refused)
        {
            throw new AdapterFailureException(
                AdapterFailureKind.Unreachable,
                nativeCode: null,
                retrySafe: false,
                $"AI CLI '{Id}': {refused.Message}",
                innerException: refused,
                nodeId: AiFailure.NodeIdOf(Id));
        }

        var resolution = found ?? throw new AdapterFailureException(
            AdapterFailureKind.Unreachable,
            nativeCode: null,
            retrySafe: false,
            $"AI CLI '{Id}': the executable '{Executable}' was not found. Install it and put it on PATH, or configure its executable.",
            nodeId: AiFailure.NodeIdOf(Id));

        var request = CliExecutableResolver.BuildRequest(resolution, arguments, workingDirectory, input, ProcessEnvironment, timeout);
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
    /// an exit code means what <see cref="Failures"/> says. The message carries a redacted notice when supplied,
    /// otherwise the bounded stderr or stdout.</summary>
    protected AdapterFailureException Failed(CliExit exit, string? redactedNotice = null)
    {
        ArgumentNullException.ThrowIfNull(exit);
        var code = exit.Code.ToString(CultureInfo.InvariantCulture);
        var meaning = exit.TimedOut ? AdapterFailureKind.Timeout : Failures.Classify(exit.Code);
        var what = exit.TimedOut ? "did not finish in the time it was given" : $"exited with code {code}";
        var detail = redactedNotice ?? exit.Error ?? exit.Output;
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
        var code = process.Redact(nativeCode);
        return new AdapterFailureException(
            meaning,
            code,
            meaning.Kind.IsTransient(),
            $"AI CLI '{Id}' reported a failure{(code is null ? "" : $" ({code})")}{(said is null ? "." : $": {said}")}",
            nodeId: AiFailure.NodeIdOf(Id));
    }

    /// <summary>A whole answer from <paramref name="run"/>, a CLI's stream read to its end: the deltas joined, and the
    /// final chunk's tool calls, finish, usage and model. A CLI that streams answers <see cref="ExecuteCli"/> with it.</summary>
    protected async Task<AiChatResponse> Whole(IAsyncEnumerable<AiChatChunk> run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var text = new System.Text.StringBuilder();
        AiChatChunk? final = null;
        await foreach (var chunk in run.ConfigureAwait(false))
        {
            text.Append(chunk.DeltaText);
            final = chunk;
        }

        return new AiChatResponse
        {
            Text = text.ToString(),
            Finish = final?.Finish ?? AiFinishReason.Stop,
            NativeFinish = final?.NativeFinish,
            TokensIn = final?.TokensIn,
            TokensOut = final?.TokensOut,
            Model = final?.Model,
            AdapterId = Id,
            ToolCalls = final?.ToolCalls
        };
    }

    // A link the agent planted (a symlink or junction, to a file or a directory) is never followed out of the sandbox.
    private static readonly EnumerationOptions ImageSearch = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
    };

    private static readonly string[] ImageExtensions = [".png", ".webp", ".jpg", ".jpeg"];

    /// <summary>The image file a CLI wrote last anywhere under <paramref name="directory"/>, or null when there is
    /// none (or no such directory).</summary>
    protected static string? NewestImage(string? directory)
        => string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)
            ? null
            : Directory.EnumerateFiles(directory, "*.*", ImageSearch)
                .Where(static path => ImageExtensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
                .Where(static path => new FileInfo(path).LinkTarget is null)
                .OrderByDescending(static path => File.GetLastWriteTimeUtc(path))
                .FirstOrDefault();

    /// <summary>The image file at <paramref name="path"/> as an answer naming <paramref name="model"/>, its format
    /// read from its first bytes, else its extension.</summary>
    protected static async Task<ImagineResponse> Image(string path, string model, CancellationToken ct)
    {
        var bytes = await File.ReadAllBytesAsync(path, ct).ConfigureAwait(false);
        return new ImagineResponse { Image = bytes, Format = FormatOf(bytes, path), Model = model };
    }

    private static ImageFormat FormatOf(byte[] bytes, string path)
    {
        switch (AiMedia.Sniff(bytes))
        {
            case "image/png": return ImageFormat.Png;
            case "image/jpeg": return ImageFormat.Jpeg;
            case "image/webp": return ImageFormat.WebP;
        }

        var extension = Path.GetExtension(path);
        if (extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)) return ImageFormat.Jpeg;
        return extension.Equals(".webp", StringComparison.OrdinalIgnoreCase) ? ImageFormat.WebP : ImageFormat.Png;
    }
}
