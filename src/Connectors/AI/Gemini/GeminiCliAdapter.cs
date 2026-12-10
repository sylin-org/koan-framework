using System.Runtime.CompilerServices;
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
/// The Gemini CLI (Ai§2 gemini row): what is gemini's own and nothing else. The sub-layer hosts the process, sandboxes
/// attachments, resolves the executable and probes it; the layer renders the transcript and the instructed schema and
/// tool envelope, and frames and assembles the stream. This adapter keeps its argv, the stream-json vocabulary
/// (<c>init</c>, <c>message</c>, <c>result</c> with its stats, <c>error</c>), the image file it asks for, and where
/// gemini keeps its sign-in. Gemini takes no schema flag, so it declares no <see cref="INativeSchema"/>: a schema and
/// the tool envelope go as instructions in the prompt.
/// </summary>
internal sealed class GeminiCliAdapter : CliAdapterBase, IChatStream, IImagine
{
    /// <summary>The Gemini CLI signs in under <c>~/.gemini</c>.</summary>
    private static readonly CliProfile Gemini = new()
    {
        AuthFiles = ["~/.gemini/oauth_creds.json", "~/.gemini/google_accounts.json"]
    };

    private readonly GeminiCliOptions _options;
    private readonly IReadOnlyDictionary<string, string?>? _environment;

    /// <summary>The Gemini CLI for <paramref name="options"/>; <paramref name="apiKey"/>, the vendor's configured key,
    /// is passed to the child as <c>GEMINI_API_KEY</c> when present;
    /// <paramref name="home"/> is the host's CLI home (<see cref="AiCliOptions.Home"/>), the process's own when null.</summary>
    public GeminiCliAdapter(GeminiCliOptions options, string? apiKey = null, ICliProcessRunner? runner = null, string? home = null)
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
                Capability: "Google Gemini CLI transport",
                Risk: "Koan invokes the locally installed 'gemini' CLI subprocess using local developer credentials.",
                Remedy: $"set {Constants.Cli.Section}:AllowInProduction=true or configure GEMINI_API_KEY for the Cloud API",
                Consent: options.AllowInProduction),
            Reach = AiReach.HostAgent,
            CallerPrompts = CallerPromptsConsent(Constants.Cli.Executable, Constants.Cli.Section, options.AllowCallerPrompts),
            Routes = string.IsNullOrWhiteSpace(options.Executable) ? [] : [options.Executable],
            RouteSetting = Constants.Cli.Section + ":Executable",
            Node = new AdapterProfile { Credential = CredentialResolver.Optional.FromOptions(Constants.Section + ":ApiKey", apiKey) },
            DefaultLimits = new() { Sees = true, Reads = true }
        }, options.Model);
    }

    public override string Id => Constants.Cli.Type;
    public override string Name => Constants.Cli.DisplayName;
    public override AiProfile Ai { get; }

    protected override CliProfile Cli => Gemini;
    protected override FailureMap Failures => GeminiFailures.Map;
    protected override IReadOnlyDictionary<string, string?>? ChildEnvironment => _environment;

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

    // One run of `gemini -p "" --output-format stream-json`, the prompt on stdin: the assistant's text as it arrives,
    // then, once the process exits cleanly, the final chunk with the tool calls, finish and usage. A structured answer
    // (a schema, JSON mode or the tool envelope) is read whole and taken out of any fences, never streamed as raw
    // JSON. Error results and events end the run. A warning remains nonterminal until the result.
    private async IAsyncEnumerable<AiChatChunk> Run(
        AiChatRequest request,
        CliAttachmentSandbox sandbox,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var envelope = request.Options?.ResponseSchema is not JsonElement && request.Tools is { Count: > 0 };
        var instruction = Instruction(request, envelope);
        var structured = instruction is not null;
        var answer = new AiStreamAssembler(Id, Ai.Usage);
        answer.Text(null, CliModel(request.Model));
        var said = new StringBuilder();
        var completed = false;
        string? notice = null;

        List<string> args = ["-p", "", "--output-format", "stream-json"];
        if (CliModel(request.Model) is { } model) args.AddRange(["-m", model]);
        var transcript = AiTranscript.Render(request.Messages, sandbox.Files.Select(static file => "@" + file.FileName));

        await using var process = await Start(args, sandbox.SandboxDirectory, instruction is null ? transcript : instruction + "\n\n" + transcript, Timeout, ct)
            .ConfigureAwait(false);
        await foreach (var item in AiStreamReader.Read(process.Output, AiStreamFraming.JsonLines, ct).ConfigureAwait(false))
        {
            var line = item.Read(Id, GeminiCliJson.Default.GeminiCliLine);
            string? piece = null;
            switch (line.Type)
            {
                case "init":
                    answer.Text(null, line.Model);
                    break;
                case "error" when line.Severity == "warning":
                    notice = GeminiCliJson.Said(line.Message) ?? GeminiCliJson.Fault(line.Error).Message;
                    break;
                case "error":
                    var (errorCode, detail) = GeminiCliJson.Fault(line.Error);
                    throw Failed(process, errorCode, GeminiCliJson.Said(line.Message) ?? detail);
                case "message" when line.Role is null or "assistant" or "model" && line.Content is { ValueKind: JsonValueKind.String } content:
                    // A delta is a piece; without the flag the line carries the text so far.
                    var text = content.GetString() ?? "";
                    piece = line.Delta == true ? text : text.Length > said.Length ? text[said.Length..] : null;
                    break;
                case "result" when line.Status == "error" || GeminiCliJson.Fault(line.Error).Message is not null:
                    var (code, message) = GeminiCliJson.Fault(line.Error);
                    throw Failed(process, code, message ?? notice);
                case "result":
                    answer.Usage(line.Stats?.InputTokens, line.Stats?.OutputTokens);
                    completed = line.Status == "success";
                    if (GeminiCliJson.Said(line.Response) is { } whole && whole.Length > said.Length) piece = whole[said.Length..];
                    break;
            }

            if (string.IsNullOrEmpty(piece)) continue;
            said.Append(piece);
            if (!structured && answer.Text(piece) is { } chunk) yield return chunk;
        }

        var exit = await process.Exit(ct).ConfigureAwait(false);
        if (!exit.Succeeded) throw Failed(exit, process.Redact(notice));
        if (notice is not null && !completed) throw Failed(process, null, notice);
        if (said.Length == 0) throw AiFailure.Empty(Id, "The Gemini CLI ended without an answer.");

        var finish = AiFinishReason.Stop;
        if (structured)
        {
            var json = AiInstructed.Json(said.ToString());
            if (envelope && AiInstructed.TryReadToolCalls(json, out var rest, out var calls))
            {
                json = rest;
                for (var index = 0; index < (calls?.Count ?? 0); index++)
                    answer.ToolCallDelta(index, calls![index].Id, calls[index].Name, calls[index].ArgumentsJson);
                if (calls is { Count: > 0 }) finish = AiFinishReason.ToolCalls;
            }

            if (answer.Text(json) is { } read) yield return read;
        }

        answer.Finish(finish, null);
        yield return answer.Final();
    }

    // What the prompt asks of the answer's form: the schema, the tool envelope with its schema, or JSON; else nothing.
    private static string? Instruction(AiChatRequest request, bool envelope)
        => request.Options?.ResponseSchema is JsonElement schema ? AiInstructed.Schema(schema, request.Options.ResponseSchemaName)
            : envelope ? AiInstructed.ToolDirective + "\n\n" + AiInstructed.ToolCatalog(request.Tools!, withSchema: true)
            : AiInstructed.JsonMode(request.Options);

    /// <summary>One image, which gemini writes into the sandbox as a file: the run names no image model, it is driven
    /// by the CLI's chat model. The run approves every action (<c>--yolo</c>), so it needs the options'
    /// <see cref="GeminiCliOptions.AllowImagine"/> (AI-0050).</summary>
    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Prompt);
        if (!_options.AllowImagine) throw WriteAccessRefused("Imagine", $"{Constants.Cli.Section}:{nameof(GeminiCliOptions.AllowImagine)}");

        using var sandbox = new CliAttachmentSandbox([]);
        List<string> args = ["-p", "", "--output-format", "json", "--yolo"];
        var model = CliModel(Ai.DefaultModels.GetValueOrDefault(AiVerb.Chat));
        if (model is not null) args.AddRange(["-m", model]);

        await using var process = await Start(args, sandbox.SandboxDirectory, Constants.Poster.Instruction + request.Prompt,
            TimeSpan.FromSeconds(Math.Max(Timeout.TotalSeconds, 180)), ct).ConfigureAwait(false);
        var exit = await process.Exit(ct).ConfigureAwait(false);
        if (!exit.Succeeded) throw Failed(exit);

        var asked = Path.Combine(sandbox.SandboxDirectory, Constants.Poster.FileName);
        if ((File.Exists(asked) ? asked : NewestImage(sandbox.SandboxDirectory)) is { } path)
        {
            return await Image(path, model ?? "gemini-cli-imagine", ct).ConfigureAwait(false);
        }

        throw AiFailure.Empty(Id, "The Gemini CLI finished without producing an image file.");
    }
}
