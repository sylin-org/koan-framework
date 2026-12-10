using System.Text;
using System.Text.Json;
using Koan.AI.Adapters;
using Koan.AI.Cli;
using Koan.AI.Connector.Gemini.Infrastructure;
using Koan.AI.Connector.Gemini.Options;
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

namespace Koan.AI.Connector.Gemini;

/// <summary>
/// The Antigravity CLI, <c>agy</c> (Ai§2 gemini, agy row): what is agy's own and nothing else. The sub-layer hosts the
/// process, sandboxes attachments, resolves the executable and probes it; the layer renders the transcript and the
/// instructed tool envelope. This adapter keeps its argv (the prompt goes as an argument, a schema by flag), the one
/// JSON document it prints, the image file it asks for, and where agy installs and keeps its sign-in. Agy prints its
/// answer whole, so it declares no <see cref="IChatStream"/>: the layer streams it as one chunk.
/// </summary>
internal sealed class AgyCliAdapter : CliAdapterBase, INativeSchema, IImagine
{
    // A longer prompt goes as a file in the sandbox: it is an argument, and a command line has a length limit.
    private const int PromptArgumentLimit = 8000;
    private const string PromptFile = "koan-prompt.txt";

    /// <summary>Agy installs under its own directory and signs in under <c>~/.gemini/antigravity</c>.</summary>
    private static readonly CliProfile Agy = new()
    {
        SearchDirectories = ["%LOCALAPPDATA%/agy/bin"],
        AuthFiles = ["~/.gemini/antigravity", "~/.gemini/antigravity-cli"]
    };

    private readonly AgyOptions _options;
    private readonly IReadOnlyDictionary<string, string?>? _environment;

    /// <summary>The Antigravity CLI for <paramref name="options"/>; <paramref name="apiKey"/>, the vendor's configured
    /// key, is passed to the child as <c>GEMINI_API_KEY</c> when present;
    /// <paramref name="home"/> is the host's CLI home (<see cref="AiCliOptions.Home"/>), the process's own when null.</summary>
    public AgyCliAdapter(AgyOptions options, string? apiKey = null, ICliProcessRunner? runner = null, string? home = null)
        : base(runner, home)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _environment = string.IsNullOrWhiteSpace(apiKey)
            ? null
            : new Dictionary<string, string?>(StringComparer.Ordinal) { [Constants.EnvVars.GeminiApiKey] = apiKey.Trim() };
        Ai = WithChatModel(new AiProfile
        {
            Transport = AiTransport.Subscription,
            Priority = options.Priority,
            MaxConcurrent = MaxConcurrentProcesses,
            Usage = UsageShape.Cumulative,
            Gate = new KoanMagic(
                Capability: "Google Antigravity CLI transport",
                Risk: "Koan invokes the locally installed 'agy' CLI subprocess using local developer credentials.",
                Remedy: $"set {Constants.Agy.Section}:AllowInProduction=true or configure GEMINI_API_KEY for the Cloud API",
                Consent: options.AllowInProduction),
            Reach = AiReach.HostAgent,
            CallerPrompts = CallerPromptsConsent(Constants.Agy.Executable, Constants.Agy.Section, options.AllowCallerPrompts),
            Routes = string.IsNullOrWhiteSpace(options.Executable) ? [] : [options.Executable],
            RouteSetting = Constants.Agy.Section + ":Executable",
            Node = new AdapterProfile { Credential = CredentialResolver.Optional.FromOptions(Constants.Section + ":ApiKey", apiKey) },
            DefaultLimits = new() { Sees = true, Reads = true, Constrains = true }
        }, options.Model);
    }

    public override string Id => Constants.Agy.Type;
    public override string Name => Constants.Agy.DisplayName;
    public override AiProfile Ai { get; }

    protected override CliProfile Cli => Agy;
    protected override FailureMap Failures => GeminiFailures.Map;
    protected override IReadOnlyDictionary<string, string?>? ChildEnvironment => _environment;

    private int TimeoutSeconds => _options.TimeoutSeconds > 0 ? _options.TimeoutSeconds : Constants.Agy.TimeoutSeconds;

    // One run of `agy --output-format json --print=<prompt>`: the answer is the one JSON document it prints, after
    // any lines it logged. A schema, or the tool envelope's, goes by flag and comes back as `structured_output`.
    protected override async Task<AiChatResponse> ExecuteCli(AiChatRequest request, CliAttachmentSandbox sandbox, CancellationToken ct)
    {
        var schema = request.Options?.ResponseSchema is JsonElement asked ? asked.GetRawText() : null;
        var envelope = schema is null && request.Tools is { Count: > 0 };
        if (envelope) schema = AiInstructed.ToolEnvelopeSchema;

        List<string> args =
        [
            "--output-format", "json", "--sandbox", "--disable-slash-commands", "--print-timeout", $"{TimeoutSeconds}s"
        ];
        var model = CliModel(request.Model);
        if (model is not null) args.AddRange(["--model", model]);
        if (schema is not null) args.AddRange(["--json-schema", schema]);
        args.Add("--print=" + Prompt(request, sandbox, envelope));

        await using var process = await Start(args, sandbox.SandboxDirectory, null, TimeSpan.FromSeconds(TimeoutSeconds), ct).ConfigureAwait(false);
        var output = await process.ReadOutput(ct).ConfigureAwait(false);
        var exit = await process.Exit(ct).ConfigureAwait(false);

        var answer = Read(output);
        if (answer is not null && Fault(answer) is { } fault) throw Failed(process, fault.Code, fault.Message);
        if (!exit.Succeeded) throw Failed(exit);
        if (answer is null) throw AiFailure.Empty(Id, "The Antigravity CLI ended without the JSON answer it was asked for.");

        var text = (schema is null ? null : GeminiCliJson.Said(answer.StructuredOutput)) ?? GeminiCliJson.Said(answer.Response) ?? "";
        IReadOnlyList<AiToolCall>? calls = null;
        if (envelope && AiInstructed.TryReadToolCalls(text, out var rest, out calls)) text = rest;
        if (string.IsNullOrWhiteSpace(text) && calls is not { Count: > 0 })
            throw AiFailure.Empty(Id, "The Antigravity CLI ended without an answer.");

        return new AiChatResponse
        {
            Text = text,
            Finish = calls is { Count: > 0 } ? AiFinishReason.ToolCalls : AiFinishReason.Stop,
            TokensIn = answer.Usage?.InputTokens,
            TokensOut = answer.Usage?.OutputTokens,
            Model = model,
            AdapterId = Id,
            ToolCalls = calls
        };
    }

    private static string Prompt(AiChatRequest request, CliAttachmentSandbox sandbox, bool envelope)
    {
        var transcript = AiTranscript.Render(request.Messages, sandbox.Files.Select(static file => "@" + file.FileName));
        var prompt = string.Join("\n\n", new[]
        {
            envelope ? AiInstructed.ToolDirective : null,
            envelope ? AiInstructed.ToolCatalog(request.Tools!) : AiInstructed.JsonMode(request.Options),
            transcript
        }.Where(static part => part is not null));
        if (prompt.Length <= PromptArgumentLimit) return prompt;

        File.WriteAllText(Path.Combine(sandbox.SandboxDirectory, PromptFile), prompt, Encoding.UTF8);
        return $"Read {PromptFile} in the current working directory and follow every instruction inside it.";
    }

    // The document agy printed: the whole output, else its last line that reads as one.
    private static AgyAnswer? Read(string output)
    {
        foreach (var candidate in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Reverse().Prepend(output.Trim()))
        {
            if (!candidate.StartsWith('{')) continue;
            try
            {
                if (JsonSerializer.Deserialize(candidate, GeminiCliJson.Default.AgyAnswer) is { } answer) return answer;
            }
            catch (JsonException)
            {
                // Not the document; a log line, or one line of it.
            }
        }

        return null;
    }

    // The failure agy reported: its `error`, or a status of ERROR with nothing more said.
    private static (string? Code, string Message)? Fault(AgyAnswer answer)
        => GeminiCliJson.Fault(answer.Error) is { Message: { } message } fault ? (fault.Code, message)
            : string.Equals(answer.Status, "ERROR", StringComparison.OrdinalIgnoreCase) ? (null, "The Antigravity CLI answered with status ERROR.")
            : null;

    /// <summary>One image, which agy writes into the sandbox as a file: the run names no image model, it is driven by
    /// the CLI's chat model. The run skips agy's permission prompts (<c>--dangerously-skip-permissions</c>), so it
    /// needs the options' <see cref="AgyOptions.AllowImagine"/> (AI-0050).</summary>
    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Prompt);
        if (!_options.AllowImagine) throw WriteAccessRefused("Imagine", $"{Constants.Agy.Section}:{nameof(AgyOptions.AllowImagine)}");

        using var sandbox = new CliAttachmentSandbox([]);
        var seconds = Math.Max(TimeoutSeconds, 180);
        List<string> args =
        [
            "--output-format", "json", "--sandbox", "--dangerously-skip-permissions", "--disable-slash-commands",
            "--print-timeout", $"{Math.Min(seconds, 175)}s"
        ];
        var model = CliModel(Ai.DefaultModels.GetValueOrDefault(AiVerb.Chat));
        if (model is not null) args.AddRange(["--model", model]);
        args.Add("--print=" + Constants.Poster.Instruction + request.Prompt);

        await using var process = await Start(args, sandbox.SandboxDirectory, null, TimeSpan.FromSeconds(seconds), ct).ConfigureAwait(false);
        var exit = await process.Exit(ct).ConfigureAwait(false);
        if (!exit.Succeeded) throw Failed(exit);

        var asked = Path.Combine(sandbox.SandboxDirectory, Constants.Poster.FileName);
        if ((File.Exists(asked) ? asked : NewestImage(sandbox.SandboxDirectory)) is { } path)
        {
            return await Image(path, model ?? "agy-imagine", ct).ConfigureAwait(false);
        }

        throw AiFailure.Empty(Id, "The Antigravity CLI finished without producing an image file.");
    }
}
