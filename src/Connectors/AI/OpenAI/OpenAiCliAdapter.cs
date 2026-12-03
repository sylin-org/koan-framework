using Koan.Core.Security;
using Koan.Core.Nodes;
using Koan.Core;
using Koan.AI.Limits;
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
using Koan.AI.Contracts.Sources;
using Koan.AI.Resilience;

namespace Koan.AI.Connector.OpenAI;

internal sealed partial class OpenAiCliAdapter : CliAdapterBase, INativeSchema, IImagine, IAiSourceInspector
{
    [GeneratedRegex(@"([A-Za-z]:\\[^\r\n""'`<>|]+?\.(?:png|webp|jpe?g)|/[^\r\n""'`<>|]+?\.(?:png|webp|jpe?g))", RegexOptions.IgnoreCase)]
    private static partial Regex ImageFilePathRegex();

    private static readonly string[] ImageExtensions = [".png", ".webp", ".jpg", ".jpeg"];

    /// <summary>Codex ships inside the ChatGPT editor extension and the Codex desktop app as well as through npm, and
    /// signs in under <c>~/.codex</c> or runs on <c>OPENAI_API_KEY</c>.</summary>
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
        AuthFiles = ["~/.codex/auth.json"],
        AuthVariables = [Constants.EnvironmentVariables.ApiKey]
    };

    private readonly OpenAiOptions _options;
    private readonly IReadOnlyDictionary<string, string?>? _environment;

    public OpenAiCliAdapter(OpenAiOptions? options = null, ICliProcessRunner? processRunner = null)
        : base(processRunner)
    {
        _options = options ?? new OpenAiOptions();
        _environment = string.IsNullOrWhiteSpace(_options.ApiKey)
            ? null
            : new Dictionary<string, string?>(StringComparer.Ordinal) { [Constants.EnvironmentVariables.ApiKey] = _options.ApiKey.Trim() };
        Ai = BuildProfile();
    }

    public override string Id => Constants.Cli.Type;
    public override string Name => Constants.Cli.DisplayName;
    public override string Type => Constants.Cli.Type;
    public override AiProfile Ai { get; }

    protected override CliProfile Cli => Codex;
    protected override IReadOnlyDictionary<string, string?>? ChildEnvironment => _environment;

    /// <summary>The profile of the source this CLI serves: a subscription transport gated outside development, whose
    /// route is the executable, signed in locally or keyed by <c>Koan:Ai:OpenAI:ApiKey</c>, and whose models are taken to have the
    /// limits below (Ai§4).</summary>
    private AiProfile BuildProfile() => WithChatModel(new AiProfile
    {
        Transport = AiTransport.Subscription,
        Priority = _options.CliPriority,
        MaxConcurrent = MaxConcurrentProcesses,
        Gate = new KoanMagic(
            Capability: "OpenAI Codex CLI transport",
            Risk: "Koan invokes the locally installed 'codex' CLI subprocess using local developer credentials.",
            Remedy: "set Koan:Ai:OpenAI:AllowCliInProduction=true or configure OPENAI_API_KEY for the Cloud API",
            Consent: _options.AllowCliInProduction),
        Route = _options.CliExecutable,
        Node = new AdapterProfile { Credential = CredentialResolver.Optional.FromOptions("Koan:Ai:OpenAI:ApiKey", _options.ApiKey) },
        DefaultLimits = new() { Sees = true, Reads = true, Constrains = true }
    }, _options.CliModel);

    private TimeSpan Timeout => TimeSpan.FromSeconds(_options.CliTimeoutSeconds > 0 ? _options.CliTimeoutSeconds : Constants.Defaults.CliTimeoutSeconds);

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
                ? $"Codex CLI executable resolved at '{resolution!.ResolvedToolPath}'."
                : $"Codex CLI executable '{_options.CliExecutable}' was not found on PATH."
        });
    }

    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Prompt);

        using var sandbox = new CliAttachmentSandbox([]);

        var args = new List<string>
        {
            "exec",
            "-",
            "--ephemeral",
            "--skip-git-repo-check",
            "--json",
            "-s",
            "workspace-write",
            "-c",
            "approval_policy=\"never\"",
            "-c",
            "features.image_generation=true"
        };

        var model = ResolveExplicitCliModel(request.Model);
        if (!string.IsNullOrWhiteSpace(model))
        {
            args.Add("-m");
            args.Add(model);
        }

        var prompt =
            "Use your built-in image_generation tool directly (do NOT read skills or run shell commands) to generate ONE illustration for the prompt below, and reply with the generated image path.\n\nPrompt: " +
            request.Prompt;

        string output;
        CliExit exit;
        await using (var process = await Start(args, sandbox.SandboxDirectory, prompt, TimeSpan.FromSeconds(Math.Max(Timeout.TotalSeconds, 180)), ct)
                         .ConfigureAwait(false))
        {
            output = await process.ReadOutput(ct).ConfigureAwait(false);
            exit = await process.Exit(ct).ConfigureAwait(false);
        }

        var (threadId, messages, _) = ParseJsonlMetadata(output);

        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var codexImagesRoot = string.IsNullOrWhiteSpace(userHome)
            ? null
            : Path.Combine(userHome, ".codex", "generated_images");
        var threadImagesDir = !string.IsNullOrWhiteSpace(codexImagesRoot) && !string.IsNullOrWhiteSpace(threadId)
            ? Path.Combine(codexImagesRoot, threadId)
            : null;

        try
        {
            var generatedPath = FindGeneratedImageFile(
                sandbox.SandboxDirectory,
                threadImagesDir,
                codexImagesRoot,
                messages);

            if (!string.IsNullOrWhiteSpace(generatedPath))
            {
                var bytes = await File.ReadAllBytesAsync(generatedPath, ct).ConfigureAwait(false);
                TryDetectImageFormat(bytes, generatedPath, out var format);
                return new ImagineResponse
                {
                    Image = bytes,
                    Format = format,
                    Model = model ?? "codex-imagegen"
                };
            }

            throw exit.Succeeded
                ? AiFailure.Empty(Id, "The Codex CLI finished without producing an image file.")
                : Failed(exit);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(threadImagesDir) && Directory.Exists(threadImagesDir))
            {
                try
                {
                    Directory.Delete(threadImagesDir, recursive: true);
                }
                catch
                {
                    // Best-effort cleanup of Codex thread generated_images cache.
                }
            }
        }
    }

    protected override async Task<AiChatResponse> ExecuteCli(
        AiChatRequest request,
        CliAttachmentSandbox sandbox,
        CancellationToken ct)
    {
        var prepared = PrepareInvocation(request, sandbox);
        await using var process = await Start(prepared.Arguments, sandbox.SandboxDirectory, prepared.Prompt, Timeout, ct)
            .ConfigureAwait(false);
        var output = await process.ReadOutput(ct).ConfigureAwait(false);
        var exit = await process.Exit(ct).ConfigureAwait(false);
        return ParseChatResult(process, exit, output, prepared.RequestedModel, prepared.UsesToolEnvelope);
    }

    private PreparedInvocation PrepareInvocation(AiChatRequest request, CliAttachmentSandbox sandbox)
    {
        var args = new List<string>
        {
            "exec",
            "-",
            "--sandbox",
            "read-only",
            "-c",
            "approval_policy=\"never\"",
            "--ephemeral",
            "--skip-git-repo-check",
            "--json"
        };

        var model = ResolveExplicitCliModel(request.Model);
        if (!string.IsNullOrWhiteSpace(model))
        {
            args.Add("-m");
            args.Add(model);
        }

        var nonImageFiles = new List<string>();
        foreach (var file in sandbox.Files)
        {
            if (file.MimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("-i");
                args.Add(file.FullPath);
            }
            else
            {
                nonImageFiles.Add("@" + file.FileName);
            }
        }

        var usesToolEnvelope = false;
        if (request.Options?.ResponseSchema is JsonElement responseSchema)
        {
            var schemaPath = Path.Combine(sandbox.SandboxDirectory, "output-schema.json");
            File.WriteAllText(schemaPath, responseSchema.GetRawText(), Encoding.UTF8);
            args.Add("--output-schema");
            args.Add(schemaPath);
        }
        else if (request.Tools is { Count: > 0 })
        {
            usesToolEnvelope = true;
            var schemaPath = Path.Combine(sandbox.SandboxDirectory, "tool-envelope-schema.json");
            File.WriteAllText(schemaPath, AiInstructed.ToolEnvelopeSchema, Encoding.UTF8);
            args.Add("--output-schema");
            args.Add(schemaPath);
        }

        var prompt = string.Join("\n\n", new[]
        {
            usesToolEnvelope ? AiInstructed.ToolDirective : null,
            usesToolEnvelope ? AiInstructed.ToolCatalog(request.Tools!) : null,
            AiTranscript.Render(request.Messages, nonImageFiles)
        }.Where(static part => !string.IsNullOrWhiteSpace(part)));
        return new PreparedInvocation(args, prompt, model, usesToolEnvelope);
    }

    private string? ResolveExplicitCliModel(string? requestModel)
    {
        if (!string.IsNullOrWhiteSpace(requestModel))
        {
            var trimmed = requestModel.Trim();
            if (!string.Equals(trimmed, Constants.Cli.DefaultSentinelModel, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trimmed, Constants.Cli.Type, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trimmed, Constants.Defaults.ImageModel, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trimmed, "dall-e-3", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trimmed, "dall-e-2", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }
        }

        return string.IsNullOrWhiteSpace(_options.CliModel) ? null : _options.CliModel.Trim();
    }

    private AiChatResponse ParseChatResult(CliProcess process, CliExit exit, string output, string? requestedModel, bool usesToolEnvelope)
    {
        var messages = new List<string>();
        int? tokensIn = null;
        int? tokensOut = null;
        string? errorMessage = null;

        foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (!TryParseJsonLine(line, out var doc))
            {
                continue;
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (TryExtractStreamError(root, out var err))
                {
                    errorMessage = err;
                }

                if (TryExtractAgentMessageText(root, out var msgText) && !string.IsNullOrEmpty(msgText))
                {
                    messages.Add(msgText);
                }

                if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
                {
                    if (usage.TryGetProperty("input_tokens", out var inEl) && inEl.TryGetInt32(out var inVal))
                    {
                        tokensIn = inVal;
                    }

                    if (usage.TryGetProperty("output_tokens", out var outEl) && outEl.TryGetInt32(out var outVal))
                    {
                        tokensOut = outVal;
                    }
                }
            }
        }

        if (!exit.Succeeded)
        {
            throw errorMessage is not null ? Failed(process, null, errorMessage) : Failed(exit);
        }

        var finalText = messages.Count > 0 ? string.Join("\n", messages) : output.Trim();
        if (usesToolEnvelope && AiInstructed.TryReadToolCalls(finalText, out var envelopeText, out var toolCalls))
        {
            return new AiChatResponse
            {
                Text = envelopeText,
                Finish = toolCalls is { Count: > 0 } ? AiFinishReason.ToolCalls : AiFinishReason.Stop,
                TokensIn = tokensIn,
                TokensOut = tokensOut,
                Model = requestedModel,
                AdapterId = Id,
                ToolCalls = toolCalls
            };
        }

        return new AiChatResponse
        {
            Text = finalText,
            Finish = AiFinishReason.Stop,
            TokensIn = tokensIn,
            TokensOut = tokensOut,
            Model = requestedModel,
            AdapterId = Id
        };
    }

    private static bool TryParseJsonLine(string line, out JsonDocument doc)
    {
        if (line.Length == 0 || line[0] != '{')
        {
            doc = null!;
            return false;
        }

        try
        {
            doc = JsonDocument.Parse(line);
            return true;
        }
        catch (JsonException)
        {
            doc = null!;
            return false;
        }
    }

    private static bool TryExtractStreamError(JsonElement root, out string? error)
    {
        if (root.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
        {
            var type = typeEl.GetString();
            if (string.Equals(type, "error", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(type, "turn.failed", StringComparison.OrdinalIgnoreCase))
            {
                if (root.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String)
                {
                    error = msgEl.GetString();
                    return true;
                }

                if (root.TryGetProperty("error", out var errEl))
                {
                    error = errEl.ValueKind == JsonValueKind.String ? errEl.GetString() : errEl.GetRawText();
                    return true;
                }
            }
        }

        error = null;
        return false;
    }

    private static bool TryExtractAgentMessageText(JsonElement root, out string? text)
    {
        if (root.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String)
        {
            var eventType = typeEl.GetString();
            if (string.Equals(eventType, "agent_message", StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("text", out var directText) &&
                directText.ValueKind == JsonValueKind.String)
            {
                text = directText.GetString();
                return true;
            }

            if (string.Equals(eventType, "item.completed", StringComparison.OrdinalIgnoreCase) &&
                root.TryGetProperty("item", out var itemEl) &&
                itemEl.ValueKind == JsonValueKind.Object &&
                itemEl.TryGetProperty("type", out var itemTypeEl) &&
                string.Equals(itemTypeEl.GetString(), "agent_message", StringComparison.OrdinalIgnoreCase))
            {
                if (itemEl.TryGetProperty("text", out var itemText) && itemText.ValueKind == JsonValueKind.String)
                {
                    text = itemText.GetString();
                    return true;
                }

                if (itemEl.TryGetProperty("content", out var contentArr) && contentArr.ValueKind == JsonValueKind.Array)
                {
                    var sb = new StringBuilder();
                    foreach (var entry in contentArr.EnumerateArray())
                    {
                        if (entry.ValueKind == JsonValueKind.Object &&
                            entry.TryGetProperty("text", out var partText) &&
                            partText.ValueKind == JsonValueKind.String)
                        {
                            sb.Append(partText.GetString());
                        }
                    }

                    text = sb.ToString();
                    return text.Length > 0;
                }
            }
        }

        text = null;
        return false;
    }

    private static (string? ThreadId, List<string> Messages, string? ErrorMessage) ParseJsonlMetadata(string? standardOutput)
    {
        string? threadId = null;
        var messages = new List<string>();
        string? errorMessage = null;

        foreach (var rawLine in (standardOutput ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (!TryParseJsonLine(line, out var doc))
            {
                continue;
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (root.TryGetProperty("type", out var typeEl) &&
                    typeEl.ValueKind == JsonValueKind.String &&
                    string.Equals(typeEl.GetString(), "thread.started", StringComparison.OrdinalIgnoreCase) &&
                    root.TryGetProperty("thread_id", out var tidEl) &&
                    tidEl.ValueKind == JsonValueKind.String)
                {
                    threadId = tidEl.GetString();
                }

                if (TryExtractStreamError(root, out var err))
                {
                    errorMessage = err;
                }

                if (TryExtractAgentMessageText(root, out var msgText) && !string.IsNullOrEmpty(msgText))
                {
                    messages.Add(msgText);
                }
            }
        }

        return (threadId, messages, errorMessage);
    }

    private static string? FindGeneratedImageFile(
        string sandboxDirectory,
        string? threadImagesDir,
        string? codexImagesRoot,
        IReadOnlyList<string> messages)
    {
        var sandboxMatch = FindNewestImageInDirectory(sandboxDirectory);
        if (sandboxMatch is not null)
        {
            return sandboxMatch;
        }

        if (!string.IsNullOrWhiteSpace(threadImagesDir))
        {
            var threadMatch = FindNewestImageInDirectory(threadImagesDir);
            if (threadMatch is not null)
            {
                return threadMatch;
            }
        }

        var fullSandboxRoot = EnsureTrailingSeparator(Path.GetFullPath(sandboxDirectory));
        var fullCodexRoot = !string.IsNullOrWhiteSpace(codexImagesRoot)
            ? EnsureTrailingSeparator(Path.GetFullPath(codexImagesRoot))
            : null;

        foreach (var msg in messages)
        {
            foreach (Match match in ImageFilePathRegex().Matches(msg))
            {
                var candidate = match.Groups[1].Value.Trim();
                try
                {
                    var fullCandidate = Path.GetFullPath(candidate);
                    var allowed = fullCandidate.StartsWith(fullSandboxRoot, StringComparison.OrdinalIgnoreCase) ||
                        (fullCodexRoot is not null && fullCandidate.StartsWith(fullCodexRoot, StringComparison.OrdinalIgnoreCase));
                    if (allowed && File.Exists(fullCandidate))
                    {
                        return fullCandidate;
                    }
                }
                catch
                {
                    // Ignore malformed candidate paths in model prose.
                }
            }
        }

        return null;
    }

    private static string? FindNewestImageInDirectory(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        return Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories)
            .Where(static path => ImageExtensions.Any(ext => path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(static path => File.GetLastWriteTimeUtc(path))
            .FirstOrDefault();
    }

    private static string EnsureTrailingSeparator(string path)
        => path.EndsWith(Path.DirectorySeparatorChar) ? path : path + Path.DirectorySeparatorChar;

    private sealed record PreparedInvocation(
        IReadOnlyList<string> Arguments,
        string Prompt,
        string? RequestedModel,
        bool UsesToolEnvelope);
}
