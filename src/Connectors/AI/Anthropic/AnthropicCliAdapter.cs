using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Koan.AI.Adapters;
using Koan.AI.Cli;
using Koan.AI.Connector.Anthropic.Infrastructure;
using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Koan.AI.Limits;
using Koan.AI.Resilience;
using Koan.AI.Streaming;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Security;

namespace Koan.AI.Connector.Anthropic;

/// <summary>
/// The Claude CLI (Ai§2 claude row), the reference CLI adapter: what is claude's own and nothing else. The sub-layer
/// hosts the process, sandboxes attachments, resolves the executable and probes it; the layer renders the transcript
/// and the instructed tool envelope, and frames and assembles the stream. This adapter keeps its argv, the
/// stream-json vocabulary (<c>stream_event</c> deltas, <c>assistant</c>, <c>result</c> with its cache token fields
/// and <c>modelUsage</c>), its error codes and where it keeps its sign-in.
/// </summary>
internal sealed class AnthropicCliAdapter : CliAdapterBase, IChatStream, INativeSchema, IAiSourceInspector
{
    /// <summary>Claude signs in under <c>~/.claude</c>, or runs on <c>ANTHROPIC_API_KEY</c>.</summary>
    private static readonly CliProfile Claude = new()
    {
        AuthFiles = ["~/.claude/.credentials.json", "~/.claude.json"],
        AuthVariables = [Constants.EnvironmentVariables.ApiKey]
    };

    /// <summary>Anthropic's error types (a <c>stream_event</c> error) and the result subtype that means a run was cut off.</summary>
    private static readonly FailureMap Codes = new(
        ("authentication_error", AdapterFailureKind.Unauthenticated),
        ("permission_error", AdapterFailureKind.Forbidden),
        ("rate_limit_error", AdapterFailureKind.RateLimited),
        ("overloaded_error", AdapterFailureKind.Overloaded),
        ("invalid_request_error", AdapterFailureKind.InvalidRequest),
        ("not_found_error", AdapterFailureKind.NotFound),
        ("api_error", AdapterFailureKind.Transient),
        ("error_max_turns", AdapterFailureKind.InvalidRequest));

    private readonly AnthropicCliOptions _options;
    private readonly IReadOnlyDictionary<string, string?>? _environment;

    /// <summary>The Claude CLI for <paramref name="options"/>; <paramref name="apiKey"/>, the vendor's configured key,
    /// is passed to the child as <c>ANTHROPIC_API_KEY</c> when present.</summary>
    public AnthropicCliAdapter(AnthropicCliOptions options, string? apiKey = null, ICliProcessRunner? runner = null)
        : base(runner)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _environment = string.IsNullOrWhiteSpace(apiKey)
            ? null
            : new Dictionary<string, string?>(StringComparer.Ordinal) { [Constants.EnvironmentVariables.ApiKey] = apiKey.Trim() };
        Ai = WithChatModel(new AiProfile
        {
            Transport = AiTransport.Subscription,
            Priority = options.Priority,
            MaxConcurrent = MaxConcurrentProcesses,
            Usage = UsageShape.Cumulative,
            Gate = new KoanMagic(
                Capability: "Anthropic Claude CLI transport",
                Risk: "Koan invokes the locally installed 'claude' CLI subprocess using local developer credentials.",
                Remedy: $"set {Constants.Cli.Section}:AllowInProduction=true or configure ANTHROPIC_API_KEY for the Cloud API",
                Consent: options.AllowInProduction),
            Route = options.Executable,
            Node = new AdapterProfile { Credential = CredentialResolver.Optional.FromOptions(Constants.Section + ":ApiKey", apiKey) },
            DefaultLimits = new() { Sees = true, Reads = true, Constrains = true }
        }, options.Model);
    }

    public override string Id => Constants.Cli.Type;
    public override string Name => Constants.Cli.DisplayName;
    public override AiProfile Ai { get; }

    protected override CliProfile Cli => Claude;
    protected override IReadOnlyDictionary<string, string?>? ChildEnvironment => _environment;
    protected override FailureMap Failures => Codes;

    private TimeSpan Timeout => TimeSpan.FromSeconds(_options.TimeoutSeconds > 0 ? _options.TimeoutSeconds : Constants.Cli.TimeoutSeconds);

    public Task<AiSourceInspection> Inspect(AiSourceCandidate candidate, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var resolution = Resolve();
        return Task.FromResult(new AiSourceInspection
        {
            Provider = Type,
            Endpoint = candidate.Endpoint,
            Available = resolution is not null,
            Capabilities = new HashSet<string>(AiCapabilities.Of(this), StringComparer.OrdinalIgnoreCase),
            Detail = resolution is not null
                ? $"Claude CLI executable resolved at '{resolution.ResolvedToolPath}'."
                : $"Claude CLI executable '{_options.Executable}' was not found on PATH."
        });
    }

    public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var sandbox = new CliAttachmentSandbox(AiMedia.FromChatRequest(request));
        await foreach (var chunk in Run(request, sandbox, ct).ConfigureAwait(false)) yield return chunk;
    }

    /// <summary>A whole answer: the same run as a stream, read to its end.</summary>
    protected override async Task<AiChatResponse> ExecuteCli(AiChatRequest request, CliAttachmentSandbox sandbox, CancellationToken ct)
    {
        var text = new StringBuilder();
        AiChatChunk? final = null;
        await foreach (var chunk in Run(request, sandbox, ct).ConfigureAwait(false))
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

    // One run of `claude -p --output-format stream-json`: text deltas as they arrive, then, once the process exits
    // cleanly, the final chunk with the result's tool calls, finish and usage. A structured answer (a schema or the
    // tool envelope) is read from the result, never streamed as raw JSON.
    private async IAsyncEnumerable<AiChatChunk> Run(
        AiChatRequest request,
        CliAttachmentSandbox sandbox,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var schema = request.Options?.ResponseSchema is JsonElement;
        var envelope = !schema && request.Tools is { Count: > 0 };
        var structured = schema || envelope;
        var answer = new AiStreamAssembler(Id, Ai.Usage);
        answer.Text(null, ModelOf(request));
        var emitted = 0;
        var answered = false;

        await using var process = await Start(Arguments(request, envelope), sandbox.SandboxDirectory, Prompt(request, sandbox, envelope), Timeout, ct)
            .ConfigureAwait(false);
        await foreach (var item in AiStreamReader.Read(process.Output, AiStreamFraming.JsonLines, ct).ConfigureAwait(false))
        {
            var line = item.Read(Id, AnthropicJson.Default.ClaudeLine);
            switch (line.Type)
            {
                case "system":
                    answer.Text(null, line.Model);
                    break;
                case "stream_event" when line.Event?.Type == "error":
                    throw Failed(process, line.Event.Error?.Type, line.Event.Error?.Message);
                case "stream_event" when line.Event?.Type == "message_start":
                    answer.Text(null, line.Event.Message?.Model);
                    break;
                case "stream_event" when !structured && line.Event is { Type: "content_block_delta", Delta: { Type: "text_delta", Text: { } delta } }:
                    if (answer.Text(delta) is { } chunk)
                    {
                        emitted += delta.Length;
                        yield return chunk;
                    }

                    break;
                case "assistant" when !structured:
                    // Without partial messages the whole message arrives here; with them, only what no delta carried.
                    var whole = string.Concat((line.Message?.Content ?? []).Where(static b => b.Type == "text").Select(static b => b.Text));
                    if (whole.Length > emitted && answer.Text(whole[emitted..], line.Message?.Model) is { } rest)
                    {
                        emitted = whole.Length;
                        yield return rest;
                    }

                    break;
                case "result" when line.IsError == true:
                    throw Failed(process, line.Subtype, Said(line.Result));
                case "result":
                    var said = (structured ? Said(line.StructuredOutput) : null) ?? Said(line.Result) ?? "";
                    var finish = AiFinishReason.Stop;
                    if (envelope && AiInstructed.TryReadToolCalls(said, out var text, out var calls))
                    {
                        said = text;
                        for (var index = 0; index < (calls?.Count ?? 0); index++)
                            answer.ToolCallDelta(index, calls![index].Id, calls[index].Name, calls[index].ArgumentsJson);
                        if (calls is { Count: > 0 }) finish = AiFinishReason.ToolCalls;
                    }

                    answer.Finish(finish, null);
                    answer.Usage(
                        line.Usage?.InputTokens is { } uncached
                            ? uncached + (line.Usage.CacheCreationInputTokens ?? 0) + (line.Usage.CacheReadInputTokens ?? 0)
                            : null,
                        line.Usage?.OutputTokens);
                    if (said.Length > emitted && answer.Text(said[emitted..], line.ModelUsage?.Keys.FirstOrDefault()) is { } tail)
                    {
                        emitted = said.Length;
                        yield return tail;
                    }
                    else
                    {
                        answer.Text(null, line.ModelUsage?.Keys.FirstOrDefault());
                    }

                    answered = true;
                    break;
                case "error":
                    throw Failed(process, Code(line.Error), Message(line.Error));
            }
        }

        var exit = await process.Exit(ct).ConfigureAwait(false);
        if (!exit.Succeeded) throw Failed(exit);
        if (!answered) throw AiFailure.Empty(Id, "The Claude CLI ended without a result.");
        yield return answer.Final();
    }

    private List<string> Arguments(AiChatRequest request, bool envelope)
    {
        List<string> args =
        [
            "-p", "--safe-mode", "--strict-mcp-config", "--no-chrome", "--tools", "", "--no-session-persistence",
            "--output-format", "stream-json", "--verbose", "--include-partial-messages"
        ];

        var system = string.Join("\n\n", new[] { AiTranscript.System(request.Messages), envelope ? AiInstructed.ToolDirective : null }
            .Where(static part => !string.IsNullOrWhiteSpace(part)));
        if (system.Length > 0) args.AddRange(["--system-prompt", system]);
        if (ModelOf(request) is { } model) args.AddRange(["--model", model]);
        if (request.Options?.ResponseSchema is JsonElement schema) args.AddRange(["--json-schema", schema.GetRawText()]);
        else if (envelope) args.AddRange(["--json-schema", AiInstructed.ToolEnvelopeSchema]);
        return args;
    }

    private static string Prompt(AiChatRequest request, CliAttachmentSandbox sandbox, bool envelope)
    {
        var transcript = AiTranscript.Render(
            request.Messages.Where(static message => !AiTranscript.IsSystem(message)),
            sandbox.Files.Select(static file => "@" + file.FileName));
        return envelope ? AiInstructed.ToolCatalog(request.Tools!) + "\n\n" + transcript : transcript;
    }

    // The layer resolves a missing model to the profile's default; "default" and the adapter's own name leave the
    // choice to the CLI.
    private static string? ModelOf(AiChatRequest request)
        => request.Model?.Trim() is { Length: > 0 } model &&
           !model.Equals(Constants.Cli.DefaultSentinelModel, StringComparison.OrdinalIgnoreCase) &&
           !model.Equals(Constants.Cli.Type, StringComparison.OrdinalIgnoreCase)
            ? model
            : null;

    private static string? Said(JsonElement? value) => value switch
    {
        { ValueKind: JsonValueKind.String } text => text.GetString(),
        { ValueKind: not (JsonValueKind.Null or JsonValueKind.Undefined) } other => other.GetRawText(),
        _ => null
    };

    private static string? Message(JsonElement? error)
        => error is { ValueKind: JsonValueKind.Object } found && found.TryGetProperty("message", out var message) &&
           message.ValueKind == JsonValueKind.String
            ? message.GetString()
            : Said(error);

    private static string? Code(JsonElement? error)
        => error is { ValueKind: JsonValueKind.Object } found && found.TryGetProperty("type", out var type) &&
           type.ValueKind == JsonValueKind.String
            ? type.GetString()
            : null;
}
