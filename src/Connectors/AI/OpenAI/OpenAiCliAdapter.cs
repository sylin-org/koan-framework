using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Koan.AI.Adapters;
using Koan.AI.Cli;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Limits;
using Koan.AI.Resilience;
using Koan.AI.Streaming;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Security;

namespace Koan.AI.Connector.OpenAI;

/// <summary>
/// The Codex CLI (Ai§2 codex row): what is codex's own and nothing else. The sub-layer hosts the process, sandboxes
/// attachments, resolves the executable and probes it; the layer renders the transcript and the instructed tool
/// envelope, and frames and assembles the stream. This adapter keeps its argv, the <c>codex exec --json</c> event
/// names, the <c>--output-schema</c> file, the image-generation flag with the cache the image lands in, and where
/// codex installs and keeps its sign-in.
/// </summary>
internal sealed partial class OpenAiCliAdapter : CliAdapterBase, IChatStream, INativeSchema, IImagine
{
    [GeneratedRegex(@"([A-Za-z]:\\[^\r\n""'`<>|]+?\.(?:png|webp|jpe?g)|/[^\r\n""'`<>|]+?\.(?:png|webp|jpe?g))", RegexOptions.IgnoreCase)]
    private static partial Regex ImageFilePathRegex();

    private const string ReconnectNotice = "Reconnecting... ";

    /// <summary>Codex ships inside the ChatGPT editor extension and the Codex desktop app as well as through npm, and
    /// signs in under <c>~/.codex</c>.</summary>
    private static readonly CliProfile Codex = new()
    {
        SearchDirectories = OperatingSystem.IsWindows()
            ?
            [
                "~/.vscode/extensions/openai.chatgpt-*/bin/windows-*",
                "~/.vscode-insiders/extensions/openai.chatgpt-*/bin/windows-*",
                "C:/Tools/VSCodeExtensions/openai.chatgpt-*/bin/windows-*",
                "%LOCALAPPDATA%/OpenAI/Codex/bin/*",
                "%ProgramFiles%/WindowsApps/OpenAI.Codex_*/app/resources"
            ]
            :
            [
                "/Applications/Codex.app/Contents/Resources",
                OperatingSystem.IsMacOS()
                    ? "~/.vscode/extensions/openai.chatgpt-*/bin/macos-*"
                    : "~/.vscode/extensions/openai.chatgpt-*/bin/linux-*"
            ],
        AuthFiles = ["~/.codex/auth.json"]
    };

    private readonly OpenAiCliOptions _options;
    private readonly string? _apiKey;
    private readonly IReadOnlyDictionary<string, string?>? _environment;

    /// <summary>The Codex CLI for <paramref name="options"/>; <paramref name="apiKey"/>, the vendor's configured key,
    /// is passed to the child as <c>OPENAI_API_KEY</c> when present;
    /// <paramref name="home"/> is the host's CLI home (<see cref="AiCliOptions.Home"/>), the process's own when null.</summary>
    public OpenAiCliAdapter(OpenAiCliOptions? options = null, string? apiKey = null, ICliProcessRunner? processRunner = null, string? home = null)
        : base(processRunner, home)
    {
        _options = options ?? new OpenAiCliOptions();
        _apiKey = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        _environment = _apiKey is null
            ? null
            : new Dictionary<string, string?>(StringComparer.Ordinal) { [Constants.EnvironmentVariables.ApiKey] = _apiKey };
        Ai = BuildProfile();
    }

    public override string Id => Constants.Cli.Type;
    public override string Name => Constants.Cli.DisplayName;
    public override AiProfile Ai { get; }

    protected override CliProfile Cli => Codex;
    protected override IReadOnlyDictionary<string, string?>? ChildEnvironment => _environment;

    /// <summary>The profile of the source this CLI serves: a subscription transport gated outside development, whose
    /// route is the executable, signed in locally or keyed by <c>Koan:Ai:OpenAI:ApiKey</c>, and whose models are taken to have the
    /// limits below (Ai§4).</summary>
    private AiProfile BuildProfile() => WithChatModel(new AiProfile
    {
        Transport = AiTransport.Subscription,
        Priority = _options.Priority,
        MaxConcurrent = MaxConcurrentProcesses,
        Usage = UsageShape.Cumulative,
        Gate = new KoanMagic(
            Capability: "OpenAI Codex CLI transport",
            Risk: "Koan invokes the locally installed 'codex' CLI subprocess using local developer credentials.",
            Remedy: $"set {Constants.Cli.Section}:AllowInProduction=true or configure OPENAI_API_KEY for the Cloud API",
            Consent: _options.AllowInProduction),
        Reach = AiReach.HostAgent,
        CallerPrompts = CallerPromptsConsent(Constants.Cli.Executable, Constants.Cli.Section, _options.AllowCallerPrompts),
        Routes = string.IsNullOrWhiteSpace(_options.Executable) ? [] : [_options.Executable],
        RouteSetting = Constants.Cli.Section + ":Executable",
        Node = new AdapterProfile { Credential = CredentialResolver.Optional.FromOptions(Constants.Section + ":ApiKey", _apiKey) },
        DefaultLimits = new() { Sees = true, Reads = true, Constrains = true }
    }, _options.Model);

    private TimeSpan Timeout => TimeSpan.FromSeconds(_options.TimeoutSeconds > 0 ? _options.TimeoutSeconds : Constants.Cli.TimeoutSeconds);

    public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var sandbox = new CliAttachmentSandbox(AiMedia.FromChatRequest(request));
        await foreach (var chunk in Run(request, sandbox, ct).ConfigureAwait(false)) yield return chunk;
    }

    /// <summary>A whole answer: the same run as a stream, read to its end.</summary>
    protected override Task<AiChatResponse> ExecuteCli(AiChatRequest request, CliAttachmentSandbox sandbox, CancellationToken ct)
        => Whole(Run(request, sandbox, ct));

    // One run of `codex exec - --json`: the answer's text as it arrives, then, once the process exits cleanly, the
    // final chunk with the tool calls, finish and usage. Several agent messages join with a newline. A structured
    // answer (a schema or the tool envelope) is read whole, never streamed as raw JSON. `turn.failed` ends the run;
    // an `error` line announcing a reconnect remains nonterminal until the turn ends.
    private async IAsyncEnumerable<AiChatChunk> Run(
        AiChatRequest request,
        CliAttachmentSandbox sandbox,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var schema = request.Options?.ResponseSchema is JsonElement;
        var envelope = !schema && request.Tools is { Count: > 0 };
        var answer = new AiStreamAssembler(Id, Ai.Usage);
        answer.Text(null, CliModel(request.Model));
        var said = new StringBuilder();
        var emitted = 0;
        string? reconnect = null;
        var completed = false;

        await using var process = await Start(Arguments(request, sandbox, envelope), sandbox.SandboxDirectory, Prompt(request, sandbox, envelope), Timeout, ct)
            .ConfigureAwait(false);
        await foreach (var item in AiStreamReader.Read(process.Output, AiStreamFraming.JsonLines, ct).ConfigureAwait(false))
        {
            var line = item.Read(Id, CodexJson.Default.CodexLine);
            answer.Usage(line.Usage?.InputTokens, line.Usage?.OutputTokens);
            if (line.Type == "turn.completed") completed = true;
            if (line.Type == "turn.failed") throw Failed(process, null, Reason(line));
            if (line.Type == "error")
            {
                var detail = Reason(line);
                if (detail?.StartsWith(ReconnectNotice, StringComparison.Ordinal) != true)
                    throw Failed(process, null, detail);

                reconnect = detail;
            }

            // A delta is a piece of the message now arriving; a whole message carries what no delta did and ends it.
            string? piece = null;
            var starts = emitted == 0;
            if (line.Type is "item.delta" or "agent_message_delta")
            {
                piece = Text(line.Delta, "text");
                emitted += piece?.Length ?? 0;
            }
            else if (Message(line) is { } whole)
            {
                piece = whole.Length > emitted ? whole[emitted..] : "";
                emitted = 0;
            }

            if (string.IsNullOrEmpty(piece)) continue;
            if (starts && said.Length > 0) piece = "\n" + piece;
            said.Append(piece);
            if (!schema && !envelope && answer.Text(piece) is { } chunk) yield return chunk;
        }

        var exit = await process.Exit(ct).ConfigureAwait(false);
        if (!exit.Succeeded) throw Failed(exit, process.Redact(reconnect));
        if (reconnect is not null && !completed) throw Failed(process, null, reconnect);
        if (said.Length == 0) throw AiFailure.Empty(Id, "The Codex CLI ended without an answer.");

        var text = said.ToString();
        var finish = AiFinishReason.Stop;
        if (envelope && AiInstructed.TryReadToolCalls(text, out var rest, out var calls))
        {
            text = rest;
            for (var index = 0; index < (calls?.Count ?? 0); index++)
                answer.ToolCallDelta(index, calls![index].Id, calls[index].Name, calls[index].ArgumentsJson);
            if (calls is { Count: > 0 }) finish = AiFinishReason.ToolCalls;
        }

        if ((schema || envelope) && answer.Text(text) is { } structured) yield return structured;
        answer.Finish(finish, null);
        yield return answer.Final();
    }

    private List<string> Arguments(AiChatRequest request, CliAttachmentSandbox sandbox, bool envelope)
    {
        List<string> args =
        [
            "exec", "-", "--sandbox", "read-only", "-c", "approval_policy=\"never\"", "--ephemeral", "--skip-git-repo-check", "--json"
        ];

        if (CliModel(request.Model) is { } model) args.AddRange(["-m", model]);
        foreach (var image in sandbox.Files.Where(IsImage)) args.AddRange(["-i", image.FullPath]);

        // Codex takes a schema as a file.
        var schema = request.Options?.ResponseSchema is JsonElement asked ? asked.GetRawText() : envelope ? AiInstructed.ToolEnvelopeSchema : null;
        if (schema is not null)
        {
            var path = Path.Combine(sandbox.SandboxDirectory, envelope ? "tool-envelope-schema.json" : "output-schema.json");
            File.WriteAllText(path, schema, Encoding.UTF8);
            args.AddRange(["--output-schema", path]);
        }

        return args;
    }

    // Images go by flag; every other attachment is named in the prompt.
    private static string Prompt(AiChatRequest request, CliAttachmentSandbox sandbox, bool envelope)
    {
        var transcript = AiTranscript.Render(
            request.Messages,
            sandbox.Files.Where(static file => !IsImage(file)).Select(static file => "@" + file.FileName));
        return envelope
            ? AiInstructed.ToolDirective + "\n\n" + AiInstructed.ToolCatalog(request.Tools!) + "\n\n" + transcript
            : transcript;
    }

    private static bool IsImage(CliSandboxedAttachment file)
        => file.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    // A whole agent message: `agent_message`, or `item.completed` whose item is one, its text whole or in parts.
    private static string? Message(CodexLine line) => line switch
    {
        { Type: "agent_message", Text: { } text } => text,
        { Type: "item.completed", Item: { Type: "agent_message", Text: { } text } } => text,
        { Type: "item.completed", Item: { Type: "agent_message", Content: { } parts } } => string.Concat(parts.Select(static part => part.Text)),
        _ => null
    };

    // What a failure line says: its message, or its error's.
    private static string? Reason(CodexLine line)
        => Text(line.Message, "message") ?? Text(line.Error, "message") ??
           (line.Error is { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } other ? other.GetRawText() : null);

    // A string, or the string an object holds under `member`.
    private static string? Text(JsonElement? value, string member) => value switch
    {
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { ValueKind: JsonValueKind.Object } found when found.TryGetProperty(member, out var inner) && inner.ValueKind == JsonValueKind.String => inner.GetString(),
        _ => null
    };

    /// <summary>One image from codex's built-in image tool, which has no model of its own to name: the run is driven
    /// by the CLI's chat model. Codex writes the file into the sandbox or into its own cache under the run's thread
    /// id, and names the path in its answer; the cache entry is removed once read. The run has write access to its
    /// sandbox and no approvals, so it needs the options' <see cref="OpenAiCliOptions.AllowImagine"/> (AI-0050).</summary>
    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Prompt);
        if (!_options.AllowImagine) throw WriteAccessRefused("Imagine", $"{Constants.Cli.Section}:{nameof(OpenAiCliOptions.AllowImagine)}");

        using var sandbox = new CliAttachmentSandbox([]);
        List<string> args =
        [
            "exec", "-", "--ephemeral", "--skip-git-repo-check", "--json", "-s", "workspace-write",
            "-c", "approval_policy=\"never\"", "-c", "features.image_generation=true"
        ];
        var model = CliModel(Ai.DefaultModels.GetValueOrDefault(AiVerb.Chat));
        if (model is not null) args.AddRange(["-m", model]);

        var prompt =
            "Use your built-in image_generation tool directly (do NOT read skills or run shell commands) to generate ONE illustration for the prompt below, and reply with the generated image path.\n\nPrompt: " +
            request.Prompt;

        string? thread = null;
        var messages = new List<string>();
        AdapterFailureException? turnFailure = null;
        CliExit exit;
        await using (var process = await Start(args, sandbox.SandboxDirectory, prompt, TimeSpan.FromSeconds(Math.Max(Timeout.TotalSeconds, 180)), ct)
                         .ConfigureAwait(false))
        {
            await foreach (var item in AiStreamReader.Read(process.Output, AiStreamFraming.JsonLines, ct).ConfigureAwait(false))
            {
                var line = item.Read(Id, CodexJson.Default.CodexLine);
                if (line.Type == "thread.started") thread = line.ThreadId ?? thread;
                if (line.Type is "turn.failed" or "error")
                {
                    var detail = Reason(line);
                    if (line.Type == "turn.failed" || detail?.StartsWith(ReconnectNotice, StringComparison.Ordinal) != true)
                        turnFailure ??= Failed(process, null, detail);
                }
                if (Message(line) is { Length: > 0 } message) messages.Add(message);
            }

            exit = await process.Exit(ct).ConfigureAwait(false);
        }

        // Codex writes under the home it was started with: the adapter's.
        var cache = string.IsNullOrWhiteSpace(Home) ? null : Path.Combine(Home, ".codex", "generated_images");
        var threadCache = cache is not null && thread is { Length: > 0 } &&
            thread.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? Path.Combine(cache, thread)
            : null;
        try
        {
            if (turnFailure is not null) throw turnFailure;
            if (!exit.Succeeded) throw Failed(exit);
            var path = NewestImage(sandbox.SandboxDirectory) ?? NewestImage(threadCache) ?? Named(messages, sandbox.SandboxDirectory, threadCache);
            if (path is not null) return await Image(path, model ?? "codex-imagegen", ct).ConfigureAwait(false);

            throw AiFailure.Empty(Id, "The Codex CLI finished without producing an image file.");
        }
        finally
        {
            if (threadCache is not null && Directory.Exists(threadCache))
            {
                try
                {
                    Directory.Delete(threadCache, recursive: true);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // The cache is codex's; a file it still holds is left to it.
                }
            }
        }
    }

    // An image path codex named in its answer, taken only from the sandbox or codex's own image cache.
    private static string? Named(IEnumerable<string> messages, string sandboxDirectory, string? cache)
    {
        var roots = new[] { sandboxDirectory, cache }
            .Where(static root => !string.IsNullOrWhiteSpace(root))
            .Select(static root => Path.TrimEndingDirectorySeparator(Path.GetFullPath(root!)) + Path.DirectorySeparatorChar)
            .ToArray();

        foreach (var candidate in messages.SelectMany(static message => ImageFilePathRegex().Matches(message)).Select(static match => match.Groups[1].Value.Trim()))
        {
            try
            {
                var full = Path.GetFullPath(candidate);
                if (roots.Any(root => full.StartsWith(root, Koan.Core.Routes.LocalRoute.PathComparison)) && File.Exists(full)) return full;
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Prose that only looks like a path.
            }
        }

        return null;
    }
}
