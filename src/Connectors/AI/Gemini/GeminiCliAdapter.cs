using Koan.Core.Failures;
using Koan.Core.Routes;
using Koan.Core.Security;
using Koan.Core.Nodes;
using Koan.Core;
using Koan.AI.Limits;
using System.Text;
using System.Text.Json;
using Koan.AI.Adapters;
using Koan.AI.Cli;
using Koan.AI.Connector.Gemini.Infrastructure;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resilience;

namespace Koan.AI.Connector.Gemini;

internal sealed class GeminiCliAdapter : CliAdapterBase, INativeSchema, IImagine, IAiSourceInspector
{
    private const string AgyExecutable = "agy";

    private static readonly string[] ImageExtensions = [".png", ".webp", ".jpg", ".jpeg"];

    /// <summary>The Gemini CLI signs in under <c>~/.gemini</c> or runs on a Gemini or Google key.</summary>
    private static readonly CliProfile GeminiCli = new()
    {
        AuthFiles = ["~/.gemini/oauth_creds.json", "~/.gemini/google_accounts.json"],
        AuthVariables = [Constants.EnvVars.GeminiApiKey, Constants.EnvVars.GoogleApiKey]
    };

    /// <summary>The Antigravity CLI (<c>agy</c>) installs under its own directory and signs in under
    /// <c>~/.gemini/antigravity</c>.</summary>
    private static readonly CliProfile AgyCli = new()
    {
        SearchDirectories = ["%LOCALAPPDATA%/agy/bin"],
        AuthFiles = ["~/.gemini/antigravity", "~/.gemini/antigravity-cli"],
        AuthVariables = [Constants.EnvVars.GeminiApiKey, Constants.EnvVars.GoogleApiKey]
    };

    private readonly GeminiOptions _options;
    private readonly IReadOnlyDictionary<string, string?>? _environment;

    public GeminiCliAdapter(GeminiOptions? options = null, ICliProcessRunner? processRunner = null)
        : base(processRunner)
    {
        _options = options ?? new GeminiOptions();
        _environment = string.IsNullOrWhiteSpace(_options.ApiKey)
            ? null
            : new Dictionary<string, string?>(StringComparer.Ordinal) { [Constants.EnvVars.GeminiApiKey] = _options.ApiKey.Trim() };
        Ai = BuildProfile();
    }

    public override string Id => Constants.Cli.Type;
    public override string Name => Constants.Cli.DisplayName;
    public override string Type => Constants.Cli.Type;
    public override AiProfile Ai { get; }

    protected override CliProfile Cli => GeminiCli;
    protected override IReadOnlyDictionary<string, string?>? ChildEnvironment => _environment;

    /// <summary>The profile of the source this CLI serves: a subscription transport gated outside development, whose
    /// route is the executable, signed in locally or keyed by <c>Koan:Ai:Gemini:ApiKey</c>, and whose models are taken to have the
    /// limits below (Ai§4).</summary>
    private AiProfile BuildProfile() => WithChatModel(new AiProfile
    {
        Transport = AiTransport.Subscription,
        Priority = _options.CliPriority,
        MaxConcurrent = MaxConcurrentProcesses,
        Gate = new KoanMagic(
            Capability: "Google Gemini CLI transport",
            Risk: "Koan invokes the locally installed 'gemini' CLI subprocess using local developer credentials.",
            Remedy: "set Koan:Ai:Gemini:AllowCliInProduction=true or configure GEMINI_API_KEY for the Cloud API",
            Consent: _options.AllowCliInProduction),
        Route = _options.CliExecutable,
        Node = new AdapterProfile { Credential = CredentialResolver.Optional.FromOptions("Koan:Ai:Gemini:ApiKey", _options.ApiKey) },
        DefaultLimits = new() { Sees = true, Reads = true, Constrains = true }
    }, _options.CliModel);

    private int TimeoutSeconds => _options.CliTimeoutSeconds > 0 ? _options.CliTimeoutSeconds : Constants.Defaults.CliTimeoutSeconds;

    /// <summary>Whether the Gemini CLI at <paramref name="route"/> is installed and signed in; with the default
    /// <c>gemini</c> executable not installed, the <c>agy</c> executable stands in for it.</summary>
    public override async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        var answer = await CliReadinessProbe.Probe(Runner, route, GeminiCli, ChildEnvironment, ct).ConfigureAwait(false);
        if (answer.Reason != AdapterReason.NotInstalled || !IsDefaultExecutable(route))
        {
            return answer;
        }

        var agy = await CliReadinessProbe.Probe(Runner, AgyExecutable, AgyCli, ChildEnvironment, ct).ConfigureAwait(false);
        return agy.Reason == AdapterReason.NotInstalled ? answer : agy;
    }

    /// <summary>The configured executable; with the default <c>gemini</c> not installed, <c>agy</c>.</summary>
    protected override CliExecutableResolution? Resolve()
        => CliExecutableResolver.Resolve(_options.CliExecutable, GeminiCli.SearchDirectories)
           ?? (IsDefaultExecutable(_options.CliExecutable) ? CliExecutableResolver.Resolve(AgyExecutable, AgyCli.SearchDirectories) : null);

    private static bool IsDefaultExecutable(string? executable)
        => string.Equals(executable?.Trim(), Constants.Defaults.CliExecutable, StringComparison.OrdinalIgnoreCase);

    internal static bool IsAgyResolution(CliExecutableResolution resolution)
        => string.Equals(Path.GetFileNameWithoutExtension(resolution.ResolvedToolPath), AgyExecutable, StringComparison.OrdinalIgnoreCase);

    public Task<AiSourceInspection> Inspect(
        AiSourceCandidate candidate,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var resolution = Resolve();
        var available = resolution is not null;
        return Task.FromResult(new AiSourceInspection
        {
            Provider = Type,
            Endpoint = candidate.Endpoint,
            Available = available,
            Capabilities = new HashSet<string>(AiCapabilities.Of(this), StringComparer.OrdinalIgnoreCase),
            Detail = available
                ? $"Gemini CLI executable resolved at '{resolution!.ResolvedToolPath}'."
                : $"Gemini CLI executable '{_options.CliExecutable}' was not found on PATH."
        });
    }

    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Prompt);

        var isAgy = Resolve() is { } resolution && IsAgyResolution(resolution);
        using var sandbox = new CliAttachmentSandbox([]);
        var model = ResolveExplicitCliModel(request.Model);
        var timeoutSeconds = Math.Max(TimeoutSeconds, 180);

        var prompt =
            "Generate ONE image for the prompt below and save it as poster.png in the current working directory. Reply ONLY with poster.png.\n\nPrompt: " +
            request.Prompt;

        List<string> args;
        string? standardInput = null;
        if (isAgy)
        {
            args =
            [
                "--output-format",
                "json",
                "--sandbox",
                "--dangerously-skip-permissions",
                "--disable-slash-commands",
                "--print-timeout",
                $"{Math.Min(timeoutSeconds, 175)}s"
            ];

            if (!string.IsNullOrWhiteSpace(model))
            {
                args.Add("--model");
                args.Add(model);
            }

            args.Add($"--print={prompt}");
        }
        else
        {
            args =
            [
                "-p",
                "",
                "--output-format",
                "json",
                "--yolo"
            ];

            if (!string.IsNullOrWhiteSpace(model))
            {
                args.Add("-m");
                args.Add(model);
            }

            standardInput = prompt;
        }

        CliExit exit;
        await using (var process = await Start(args, sandbox.SandboxDirectory, standardInput, TimeSpan.FromSeconds(timeoutSeconds), ct)
                         .ConfigureAwait(false))
        {
            await process.ReadOutput(ct).ConfigureAwait(false);
            exit = await process.Exit(ct).ConfigureAwait(false);
        }

        var preferredPath = Path.Combine(sandbox.SandboxDirectory, "poster.png");
        var generatedPath = File.Exists(preferredPath)
            ? preferredPath
            : Directory.EnumerateFiles(sandbox.SandboxDirectory, "*.*", SearchOption.AllDirectories)
                .Where(static path => ImageExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(static path => File.GetLastWriteTimeUtc(path))
                .FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(generatedPath) && File.Exists(generatedPath))
        {
            var bytes = await File.ReadAllBytesAsync(generatedPath, ct).ConfigureAwait(false);
            TryDetectImageFormat(bytes, generatedPath, out var format);
            return new ImagineResponse
            {
                Image = bytes,
                Format = format,
                Model = model ?? (isAgy ? "agy-imagine" : "gemini-cli-imagine")
            };
        }

        throw exit.Succeeded
            ? AiFailure.Empty(Id, $"The {(isAgy ? "Agy" : "Gemini")} CLI finished without producing an image file.")
            : Failed(exit);
    }

    protected override async Task<AiChatResponse> ExecuteCli(
        AiChatRequest request,
        CliAttachmentSandbox sandbox,
        CancellationToken ct)
    {
        var isAgy = Resolve() is { } resolution && IsAgyResolution(resolution);
        var prepared = isAgy ? PrepareAgyInvocation(request, sandbox) : PrepareInvocation(request, sandbox);
        await using var process = await Start(prepared.Arguments, sandbox.SandboxDirectory, isAgy ? null : prepared.Prompt,
            TimeSpan.FromSeconds(TimeoutSeconds), ct).ConfigureAwait(false);
        var output = (await process.ReadOutput(ct).ConfigureAwait(false)).Trim();
        var exit = await process.Exit(ct).ConfigureAwait(false);
        return isAgy
            ? ParseAgyChatResult(process, exit, output, prepared.RequestedModel, prepared.UsesJsonSchema, prepared.UsesToolEnvelope)
            : ParseChatResult(process, exit, output, prepared.RequestedModel, prepared.UsesJsonSchema, prepared.UsesToolEnvelope);
    }

    private PreparedInvocation PrepareInvocation(AiChatRequest request, CliAttachmentSandbox sandbox)
    {
        var args = new List<string>
        {
            "-p",
            "",
            "--output-format",
            "json"
        };

        var model = ResolveExplicitCliModel(request.Model);
        if (!string.IsNullOrWhiteSpace(model))
        {
            args.Add("-m");
            args.Add(model);
        }

        var prompt = BuildPrompt(request, sandbox, out var usesJsonSchema, out var usesToolEnvelope);
        return new PreparedInvocation(args, prompt, model, usesJsonSchema, usesToolEnvelope);
    }

    private PreparedInvocation PrepareAgyInvocation(AiChatRequest request, CliAttachmentSandbox sandbox)
    {
        var prompt = BuildPrompt(request, sandbox, out var usesJsonSchema, out var usesToolEnvelope);
        var args = new List<string>
        {
            "--output-format",
            "json",
            "--sandbox",
            "--disable-slash-commands",
            "--print-timeout",
            $"{TimeoutSeconds}s"
        };

        var model = ResolveExplicitCliModel(request.Model);
        if (!string.IsNullOrWhiteSpace(model))
        {
            args.Add("--model");
            args.Add(model);
        }

        if (request.Options?.ResponseSchema is JsonElement responseSchema)
        {
            args.Add("--json-schema");
            args.Add(responseSchema.GetRawText());
        }
        else if (usesToolEnvelope)
        {
            args.Add("--json-schema");
            args.Add(AiInstructed.ToolEnvelopeSchema);
        }

        var argPrompt = prompt;
        if (prompt.Length > 8000)
        {
            var promptFile = Path.Combine(sandbox.SandboxDirectory, "koan-prompt.txt");
            File.WriteAllText(promptFile, prompt, Encoding.UTF8);
            argPrompt = "Read koan-prompt.txt in the current working directory and follow every instruction inside it.";
        }

        args.Add($"--print={argPrompt}");
        return new PreparedInvocation(args, prompt, model, usesJsonSchema, usesToolEnvelope);
    }

    private string? ResolveExplicitCliModel(string? requestModel)
    {
        if (!string.IsNullOrWhiteSpace(requestModel))
        {
            var trimmed = requestModel.Trim();
            if (!string.Equals(trimmed, Constants.Cli.DefaultSentinelModel, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trimmed, Constants.Cli.Type, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trimmed, Constants.Defaults.ImageModel, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trimmed, "imagen-3.0-generate-002", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trimmed, "imagen-3.0-generate-001", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }
        }

        return string.IsNullOrWhiteSpace(_options.CliModel) ? null : _options.CliModel.Trim();
    }

    private static string BuildPrompt(
        AiChatRequest request,
        CliAttachmentSandbox sandbox,
        out bool usesJsonSchema,
        out bool usesToolEnvelope)
    {
        usesJsonSchema = request.Options?.ResponseSchema is JsonElement;
        usesToolEnvelope = !usesJsonSchema && request.Tools is { Count: > 0 };

        string? instruction = null;
        if (request.Options?.ResponseSchema is JsonElement responseSchema)
        {
            instruction = AiInstructed.Schema(responseSchema, request.Options.ResponseSchemaName);
        }
        else if (usesToolEnvelope)
        {
            instruction = AiInstructed.ToolDirective + "\n\n" + AiInstructed.ToolCatalog(request.Tools!, withSchema: true);
        }
        else if (string.Equals(request.Options?.ResponseFormat, "json", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(request.Options?.ResponseFormat, "json_object", StringComparison.OrdinalIgnoreCase))
        {
            instruction = "Respond ONLY with valid JSON.";
        }

        var transcript = AiTranscript.Render(request.Messages, sandbox.Files.Select(static f => "@" + f.FileName));
        return instruction is null ? transcript : instruction + "\n\n" + transcript;
    }

    private AiChatResponse ParseChatResult(
        CliProcess process,
        CliExit exit,
        string stdout,
        string? requestedModel,
        bool usesJsonSchema,
        bool usesToolEnvelope)
    {
        string? responseText = null;
        int? tokensIn = null;
        int? tokensOut = null;
        string? resolvedModel = requestedModel;
        string? errorMessage = null;

        if (TryParseJsonDocument(stdout, out var doc))
        {
            using (doc)
            {
                var root = doc.RootElement;
                if (TryExtractError(root, out var err))
                {
                    errorMessage = err;
                }

                if (root.TryGetProperty("response", out var respEl) &&
                    respEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    responseText = respEl.ValueKind == JsonValueKind.String
                        ? respEl.GetString()
                        : respEl.GetRawText();
                }

                ExtractStats(root, ref tokensIn, ref tokensOut, ref resolvedModel);
            }
        }

        if (errorMessage is not null) throw Failed(process, null, errorMessage);
        if (!exit.Succeeded) throw Failed(exit);

        return Answer(responseText ?? stdout, usesJsonSchema, usesToolEnvelope, tokensIn, tokensOut, resolvedModel);
    }

    private AiChatResponse ParseAgyChatResult(
        CliProcess process,
        CliExit exit,
        string stdout,
        string? requestedModel,
        bool usesJsonSchema,
        bool usesToolEnvelope)
    {
        string? responseText = null;
        int? tokensIn = null;
        int? tokensOut = null;
        string? errorMessage = null;

        if (TryParseAgyJson(stdout, out var doc))
        {
            using (doc)
            {
                var root = doc.RootElement;
                if (TryExtractError(root, out var err))
                {
                    errorMessage = err;
                }
                else if (root.TryGetProperty("status", out var statusEl) &&
                         statusEl.ValueKind == JsonValueKind.String &&
                         string.Equals(statusEl.GetString(), "ERROR", StringComparison.OrdinalIgnoreCase))
                {
                    errorMessage = "Agy CLI returned status ERROR.";
                }

                if ((usesJsonSchema || usesToolEnvelope) &&
                    root.TryGetProperty("structured_output", out var structuredEl) &&
                    structuredEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    responseText = structuredEl.ValueKind == JsonValueKind.String
                        ? structuredEl.GetString()
                        : structuredEl.GetRawText();
                }
                else if (root.TryGetProperty("response", out var respEl) &&
                         respEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                {
                    responseText = respEl.ValueKind == JsonValueKind.String
                        ? respEl.GetString()
                        : respEl.GetRawText();
                }

                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    if (TryGetInt(usage, "input_tokens", out var inVal))
                    {
                        tokensIn = inVal;
                    }

                    if (TryGetInt(usage, "output_tokens", out var outVal))
                    {
                        tokensOut = outVal;
                    }
                }
            }
        }

        if (errorMessage is not null) throw Failed(process, null, errorMessage);
        if (!exit.Succeeded) throw Failed(exit);

        return Answer(responseText ?? stdout, usesJsonSchema, usesToolEnvelope, tokensIn, tokensOut, requestedModel);
    }

    // A structured answer is read out of fences and prose; the tool envelope is read back into tool calls.
    private AiChatResponse Answer(string text, bool usesJsonSchema, bool usesToolEnvelope, int? tokensIn, int? tokensOut, string? model)
    {
        if (usesJsonSchema || usesToolEnvelope)
        {
            text = AiInstructed.Json(text);
        }

        IReadOnlyList<AiToolCall>? toolCalls = null;
        if (usesToolEnvelope && AiInstructed.TryReadToolCalls(text, out var envelopeText, out var calls))
        {
            text = envelopeText;
            toolCalls = calls;
        }

        return new AiChatResponse
        {
            Text = text,
            Finish = toolCalls is { Count: > 0 } ? AiFinishReason.ToolCalls : AiFinishReason.Stop,
            TokensIn = tokensIn,
            TokensOut = tokensOut,
            Model = model,
            AdapterId = Id,
            ToolCalls = toolCalls
        };
    }

    private static bool TryParseAgyJson(string stdout, out JsonDocument doc)
    {
        if (TryParseJsonDocument(stdout, out doc))
        {
            return true;
        }

        foreach (var rawLine in stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries).Reverse())
        {
            var line = rawLine.Trim();
            if (line.Length > 0 && line[0] == '{' && TryParseJsonDocument(line, out doc))
            {
                return true;
            }
        }

        doc = null!;
        return false;
    }

    private static void ExtractStats(
        JsonElement root,
        ref int? tokensIn,
        ref int? tokensOut,
        ref string? resolvedModel)
    {
        if (!root.TryGetProperty("stats", out var stats) || stats.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (!stats.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var totalIn = 0;
        var totalOut = 0;
        var hasIn = false;
        var hasOut = false;

        foreach (var modelProp in models.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(resolvedModel))
            {
                resolvedModel = modelProp.Name;
            }

            if (modelProp.Value.ValueKind != JsonValueKind.Object ||
                !modelProp.Value.TryGetProperty("tokens", out var tokens) ||
                tokens.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (TryGetInt(tokens, "input", out var inputCount) ||
                TryGetInt(tokens, "prompt", out inputCount))
            {
                totalIn += inputCount;
                hasIn = true;
            }

            if (TryGetInt(tokens, "candidates", out var outputCount) ||
                TryGetInt(tokens, "output", out outputCount))
            {
                totalOut += outputCount;
                hasOut = true;
            }
        }

        if (hasIn) tokensIn = totalIn;
        if (hasOut) tokensOut = totalOut;
    }

    private static bool TryGetInt(JsonElement obj, string propertyName, out int value)
    {
        if (obj.TryGetProperty(propertyName, out var el) && el.TryGetInt32(out value))
        {
            return true;
        }

        value = 0;
        return false;
    }

    private static bool TryParseJsonDocument(string raw, out JsonDocument doc)
    {
        try
        {
            doc = JsonDocument.Parse(raw);
            return true;
        }
        catch (JsonException)
        {
            doc = null!;
            return false;
        }
    }

    private static bool TryExtractError(JsonElement root, out string? error)
    {
        if (root.TryGetProperty("error", out var errEl) &&
            errEl.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            if (errEl.ValueKind == JsonValueKind.String)
            {
                error = errEl.GetString();
                return true;
            }

            if (errEl.ValueKind == JsonValueKind.Object &&
                errEl.TryGetProperty("message", out var msgEl) &&
                msgEl.ValueKind == JsonValueKind.String)
            {
                error = msgEl.GetString();
                return true;
            }

            error = errEl.GetRawText();
            return true;
        }

        if (root.TryGetProperty("type", out var typeEl) &&
            typeEl.ValueKind == JsonValueKind.String &&
            string.Equals(typeEl.GetString(), "error", StringComparison.OrdinalIgnoreCase))
        {
            error = root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                ? msgEl.GetString()
                : root.GetRawText();
            return true;
        }

        error = null;
        return false;
    }

    private sealed record PreparedInvocation(
        IReadOnlyList<string> Arguments,
        string Prompt,
        string? RequestedModel,
        bool UsesJsonSchema,
        bool UsesToolEnvelope);
}
