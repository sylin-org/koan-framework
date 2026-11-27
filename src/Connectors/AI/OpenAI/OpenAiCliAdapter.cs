using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Koan.AI.Cli;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.OpenAI;

internal sealed partial class OpenAiCliAdapter : CliAdapterBase, IImagineAdapter, IAiSourceInspector
{
    [GeneratedRegex(@"([A-Za-z]:\\[^\r\n""'`<>|]+?\.(?:png|webp|jpe?g)|/[^\r\n""'`<>|]+?\.(?:png|webp|jpe?g))", RegexOptions.IgnoreCase)]
    private static partial Regex ImageFilePathRegex();

    private static readonly string[] ImageExtensions = [".png", ".webp", ".jpg", ".jpeg"];

    internal static readonly IReadOnlySet<string> SupportedCapabilities =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiCapability.Chat,
            AiCapability.Streaming,
            AiCapability.Vision,
            AiCapability.PdfIn,
            AiCapability.JsonSchema,
            AiCapability.Tools,
            AiCapability.Imagine
        };

    private readonly ILogger<OpenAiCliAdapter> _logger;
    private readonly OpenAiOptions _options;

    public OpenAiCliAdapter(
        ILogger<OpenAiCliAdapter> logger,
        OpenAiOptions? options = null,
        ICliProcessRunner? processRunner = null)
        : base(processRunner)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? new OpenAiOptions();
    }

    public override string Id => Constants.Cli.Type;
    public override string Name => Constants.Cli.DisplayName;
    public override string Type => Constants.Cli.Type;
    public override IReadOnlySet<string> Capabilities => SupportedCapabilities;

    protected override IReadOnlyList<AiModelDescriptor> GetCuratedModels()
    {
        if (string.IsNullOrWhiteSpace(_options.CliModel))
        {
            return [];
        }

        return
        [
            new AiModelDescriptor
            {
                Name = _options.CliModel.Trim(),
                Family = "openai-cli",
                AdapterId = Id,
                AdapterType = Type
            }
        ];
    }

    public Task<AiSourceInspection> InspectAsync(
        AiSourceCandidate candidate,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var resolution = CliExecutableResolver.Resolve(_options.CliExecutable);
        var available = resolution is not null;
        return Task.FromResult(new AiSourceInspection
        {
            Provider = Type,
            Endpoint = candidate.Endpoint,
            Available = available,
            Capabilities = new HashSet<string>(Capabilities, StringComparer.OrdinalIgnoreCase),
            Detail = available
                ? $"Codex CLI executable resolved at '{resolution!.ResolvedToolPath}'."
                : $"Codex CLI executable '{_options.CliExecutable}' was not found on PATH."
        });
    }

    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Prompt);

        return await RunGatedAsync(async token =>
        {
            var resolution = ResolveExecutable();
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

            var timeout = TimeSpan.FromSeconds(Math.Max(ResolveTimeoutSeconds(), 180));
            var processRequest = CliExecutableResolver.BuildRequest(
                resolution,
                args,
                sandbox.SandboxDirectory,
                standardInput: prompt,
                environmentVariables: BuildEnvironmentOverrides(),
                timeout: timeout);

            var result = await ProcessRunner.Run(processRequest, token).ConfigureAwait(false);
            var (threadId, messages, errorMessage) = ParseJsonlMetadata(result.StandardOutput);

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
                    var bytes = await File.ReadAllBytesAsync(generatedPath, token).ConfigureAwait(false);
                    TryDetectImageFormat(bytes, generatedPath, out var format);
                    return new ImagineResponse
                    {
                        Image = bytes,
                        Format = format,
                        Model = model ?? "codex-imagegen"
                    };
                }

                var detail = !string.IsNullOrWhiteSpace(errorMessage)
                    ? errorMessage
                    : messages.Count > 0
                        ? string.Join("\n", messages)
                        : !string.IsNullOrWhiteSpace(result.StandardError)
                            ? result.StandardError.Trim()
                            : (result.StandardOutput ?? string.Empty).Trim();

                throw new InvalidOperationException(
                    $"Codex CLI image generation did not produce an image file (exit {result.ExitCode}): {detail}");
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
        }, ct).ConfigureAwait(false);
    }

    protected override async Task<AiChatResponse> ExecuteCli(
        AiChatRequest request,
        CliAttachmentSandbox sandbox,
        ICliProcessRunner runner,
        CancellationToken ct)
    {
        var resolution = ResolveExecutable();
        var prepared = PrepareInvocation(request, sandbox);
        var processRequest = CliExecutableResolver.BuildRequest(
            resolution,
            prepared.Arguments,
            sandbox.SandboxDirectory,
            standardInput: prepared.Prompt,
            environmentVariables: BuildEnvironmentOverrides(),
            timeout: TimeSpan.FromSeconds(ResolveTimeoutSeconds()));

        var result = await runner.Run(processRequest, ct).ConfigureAwait(false);
        return ParseChatResult(result, prepared.RequestedModel, prepared.UsesToolEnvelope);
    }

    public override async IAsyncEnumerable<AiChatChunk> Stream(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var resolution = ResolveExecutable();
        var attachments = AiAttachmentNormalizer.FromChatRequest(request);
        using var sandbox = new CliAttachmentSandbox(attachments);
        var prepared = PrepareInvocation(request, sandbox);
        var processRequest = CliExecutableResolver.BuildRequest(
            resolution,
            prepared.Arguments,
            sandbox.SandboxDirectory,
            standardInput: prepared.Prompt,
            environmentVariables: BuildEnvironmentOverrides(),
            timeout: TimeSpan.FromSeconds(ResolveTimeoutSeconds()));

        var result = await ProcessRunner.Run(processRequest, ct).ConfigureAwait(false);
        var index = 0;
        var emittedLength = 0;
        var yieldedAny = false;

        foreach (var rawLine in (result.StandardOutput ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (!TryParseJsonLine(line, out var doc))
            {
                continue;
            }

            using (doc)
            {
                var root = doc.RootElement;
                if (TryExtractStreamError(root, out var error))
                {
                    throw new InvalidOperationException($"Codex CLI stream failed: {error}");
                }

                if (TryExtractDeltaText(root, out var deltaText) && !string.IsNullOrEmpty(deltaText))
                {
                    emittedLength += deltaText.Length;
                    yieldedAny = true;
                    yield return new AiChatChunk
                    {
                        DeltaText = deltaText,
                        Index = index++,
                        Model = prepared.RequestedModel,
                        AdapterId = Id
                    };
                    continue;
                }

                if (TryExtractAgentMessageText(root, out var fullText) && !string.IsNullOrEmpty(fullText))
                {
                    var remaining = fullText.Length > emittedLength ? fullText[emittedLength..] : string.Empty;
                    if (remaining.Length > 0)
                    {
                        emittedLength = fullText.Length;
                        yieldedAny = true;
                        yield return new AiChatChunk
                        {
                            DeltaText = remaining,
                            Index = index++,
                            Model = prepared.RequestedModel,
                            AdapterId = Id
                        };
                    }
                }
            }
        }

        if (!yieldedAny)
        {
            var parsed = ParseChatResult(result, prepared.RequestedModel, prepared.UsesToolEnvelope);
            if (!string.IsNullOrEmpty(parsed.Text))
            {
                yield return new AiChatChunk
                {
                    DeltaText = parsed.Text,
                    Index = index,
                    Model = parsed.Model,
                    AdapterId = Id,
                    TokensOutInc = parsed.TokensOut
                };
            }
        }
    }

    private CliExecutableResolution ResolveExecutable() =>
        CliExecutableResolver.Resolve(_options.CliExecutable)
        ?? throw new InvalidOperationException(
            $"Codex CLI executable '{_options.CliExecutable}' was not found. {Constants.Cli.SetupHint}.");

    private int ResolveTimeoutSeconds() =>
        _options.CliTimeoutSeconds > 0 ? _options.CliTimeoutSeconds : Constants.Defaults.CliTimeoutSeconds;

    private IReadOnlyDictionary<string, string?>? BuildEnvironmentOverrides()
    {
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            return null;
        }

        return new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [Constants.EnvironmentVariables.ApiKey] = _options.ApiKey.Trim()
        };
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
                nonImageFiles.Add(file.FileName);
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
            File.WriteAllText(schemaPath, HostToolEnvelopeSchemaJson, Encoding.UTF8);
            args.Add("--output-schema");
            args.Add(schemaPath);
        }

        var prompt = BuildPrompt(request, nonImageFiles, usesToolEnvelope);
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

    private static string BuildPrompt(
        AiChatRequest request,
        IReadOnlyList<string> nonImageFiles,
        bool usesToolEnvelope)
    {
        var sb = new StringBuilder();
        var systemMessages = new List<string>();
        var turns = new List<(string Role, string Text)>();

        foreach (var msg in request.Messages)
        {
            var text = ExtractMessageContent(msg);
            if (string.IsNullOrWhiteSpace(text))
            {
                continue;
            }

            if (string.Equals(msg.Role, "system", StringComparison.OrdinalIgnoreCase))
            {
                systemMessages.Add(text);
            }
            else if (string.Equals(msg.Role, "tool", StringComparison.OrdinalIgnoreCase))
            {
                var label = string.IsNullOrWhiteSpace(msg.Name) ? "tool" : $"tool:{msg.Name}";
                turns.Add((label, text));
            }
            else
            {
                turns.Add((msg.Role, text));
            }
        }

        if (usesToolEnvelope)
        {
            systemMessages.Add(HostToolBridgeSystemDirective);
        }

        if (systemMessages.Count > 0)
        {
            sb.AppendLine("System instructions:");
            sb.AppendLine(string.Join("\n\n", systemMessages));
            sb.AppendLine();
        }

        if (usesToolEnvelope && request.Tools is { Count: > 0 })
        {
            AppendHostToolsCatalog(sb, request.Tools, includeInlineEnvelopeSchema: false);
        }

        if (nonImageFiles.Count > 0)
        {
            sb.Append("Attached files in the working directory: ");
            sb.AppendLine(string.Join(", ", nonImageFiles.Select(static f => $"@{f}")));
            sb.AppendLine();
        }

        if (turns.Count == 1 && string.Equals(turns[0].Role, "user", StringComparison.OrdinalIgnoreCase))
        {
            sb.Append(turns[0].Text);
        }
        else if (turns.Count > 0)
        {
            foreach (var (role, text) in turns)
            {
                sb.Append('[').Append(role).AppendLine("]");
                sb.AppendLine(text);
                sb.AppendLine();
            }
        }

        return sb.ToString().Trim();
    }

    private AiChatResponse ParseChatResult(CliProcessResult result, string? requestedModel, bool usesToolEnvelope)
    {
        var messages = new List<string>();
        int? tokensIn = null;
        int? tokensOut = null;
        string? errorMessage = null;

        foreach (var rawLine in (result.StandardOutput ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries))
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

        var finalText = messages.Count > 0
            ? string.Join("\n", messages)
            : (result.StandardOutput ?? string.Empty).Trim();

        if (result.ExitCode != 0 && messages.Count == 0)
        {
            var detail = !string.IsNullOrWhiteSpace(errorMessage)
                ? errorMessage
                : !string.IsNullOrWhiteSpace(result.StandardError)
                    ? result.StandardError.Trim()
                    : finalText;
            _logger.LogWarning("Codex CLI failed (exit {ExitCode}): {Detail}", result.ExitCode, detail);
            throw new InvalidOperationException($"Codex CLI exited with code {result.ExitCode}: {detail}");
        }

        if (usesToolEnvelope && TryParseHostToolEnvelope(finalText, out var envelopeText, out var toolCalls))
        {
            return new AiChatResponse
            {
                Text = envelopeText,
                FinishReason = toolCalls is { Count: > 0 } ? "tool_calls" : "stop",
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
            FinishReason = "stop",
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

    private static bool TryExtractDeltaText(JsonElement root, out string? text)
    {
        if (root.TryGetProperty("type", out var typeEl) &&
            typeEl.ValueKind == JsonValueKind.String &&
            (string.Equals(typeEl.GetString(), "item.delta", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(typeEl.GetString(), "agent_message_delta", StringComparison.OrdinalIgnoreCase)))
        {
            if (root.TryGetProperty("delta", out var deltaEl))
            {
                if (deltaEl.ValueKind == JsonValueKind.String)
                {
                    text = deltaEl.GetString();
                    return true;
                }

                if (deltaEl.ValueKind == JsonValueKind.Object &&
                    deltaEl.TryGetProperty("text", out var deltaTextEl) &&
                    deltaTextEl.ValueKind == JsonValueKind.String)
                {
                    text = deltaTextEl.GetString();
                    return true;
                }
            }
        }

        text = null;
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
