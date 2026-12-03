using Koan.AI.Limits;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.AI.Connector.ComfyUi.Infrastructure;
using Koan.AI.Connector.ComfyUi.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Koan.AI.Catalog;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.ComfyUi;

internal sealed class ComfyUiAdapter :
    IImagine,
    IEdit,
    IAiModelCatalog,
    IAiSourceInspector,
    IAdapterProbe,
    IDisposable
{
    private const string DefaultTxt2ImgWorkflowTemplate = """
        {
          "3": {
            "class_type": "KSampler",
            "inputs": {
              "cfg": {{CFG}},
              "denoise": 1.0,
              "latent_image": ["5", 0],
              "model": ["4", 0],
              "negative": ["7", 0],
              "positive": ["6", 0],
              "sampler_name": "euler",
              "scheduler": "normal",
              "seed": {{SEED}},
              "steps": {{STEPS}}
            }
          },
          "4": {
            "class_type": "CheckpointLoaderSimple",
            "inputs": {
              "ckpt_name": "{{CHECKPOINT}}"
            }
          },
          "5": {
            "class_type": "EmptyLatentImage",
            "inputs": {
              "batch_size": 1,
              "height": {{HEIGHT}},
              "width": {{WIDTH}}
            }
          },
          "6": {
            "class_type": "CLIPTextEncode",
            "inputs": {
              "clip": ["4", 1],
              "text": "{{PROMPT}}"
            }
          },
          "7": {
            "class_type": "CLIPTextEncode",
            "inputs": {
              "clip": ["4", 1],
              "text": "{{NEGATIVE}}"
            }
          },
          "8": {
            "class_type": "VAEDecode",
            "inputs": {
              "samples": ["3", 0],
              "vae": ["4", 2]
            }
          },
          "9": {
            "class_type": "SaveImage",
            "inputs": {
              "filename_prefix": "koan",
              "images": ["8", 0]
            }
          }
        }
        """;

    private const string DefaultImg2ImgWorkflowTemplate = """
        {
          "1": {
            "class_type": "LoadImage",
            "inputs": {
              "image": "{{IMAGE}}"
            }
          },
          "2": {
            "class_type": "VAEEncode",
            "inputs": {
              "pixels": ["1", 0],
              "vae": ["4", 2]
            }
          },
          "3": {
            "class_type": "KSampler",
            "inputs": {
              "cfg": {{CFG}},
              "denoise": {{DENOISE}},
              "latent_image": ["2", 0],
              "model": ["4", 0],
              "negative": ["7", 0],
              "positive": ["6", 0],
              "sampler_name": "euler",
              "scheduler": "normal",
              "seed": {{SEED}},
              "steps": {{STEPS}}
            }
          },
          "4": {
            "class_type": "CheckpointLoaderSimple",
            "inputs": {
              "ckpt_name": "{{CHECKPOINT}}"
            }
          },
          "6": {
            "class_type": "CLIPTextEncode",
            "inputs": {
              "clip": ["4", 1],
              "text": "{{PROMPT}}"
            }
          },
          "7": {
            "class_type": "CLIPTextEncode",
            "inputs": {
              "clip": ["4", 1],
              "text": "{{NEGATIVE}}"
            }
          },
          "8": {
            "class_type": "VAEDecode",
            "inputs": {
              "samples": ["3", 0],
              "vae": ["4", 2]
            }
          },
          "9": {
            "class_type": "SaveImage",
            "inputs": {
              "filename_prefix": "koan_edit",
              "images": ["8", 0]
            }
          }
        }
        """;

    private readonly HttpClient _http;
    private readonly AdapterGraph _graph;
    private AdapterHttp? _probe;
    private readonly ILogger<ComfyUiAdapter> _logger;
    private readonly ComfyUiOptions _options;
    private readonly ConcurrentDictionary<string, HttpClient> _endpointClients =
        new(StringComparer.OrdinalIgnoreCase);
    private int _disposed;

    public ComfyUiAdapter(
        HttpClient http,
        ILogger<ComfyUiAdapter> logger,
        AdapterGraph graph,
        ComfyUiOptions? resolvedOptions = null,
        IConfiguration? configuration = null)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _options = resolvedOptions ?? new ComfyUiOptions();
        Ai = new AiProfile
        {
            Transport = AiTransport.Local,
            Priority = _options.Priority,
            Route = Route(_options, configuration),
            Node = new AdapterProfile
            {
                Timeout = TimeSpan.FromSeconds(_options.TimeoutSeconds > 0 ? _options.TimeoutSeconds : Constants.Defaults.TimeoutSeconds),
                Credential = CredentialResolver.NoneExpected
            },
            DefaultModels = new Dictionary<AiVerb, string>
            {
                [AiVerb.Imagine] = _options.DefaultCheckpoint,
                [AiVerb.Edit] = _options.DefaultCheckpoint
            }
        };
    }

    public string Id => Constants.Adapter.Type;
    public string Name => Constants.Adapter.Name;
    public string Type => Constants.Adapter.Type;

    public AiProfile Ai { get; }

    /// <summary>
    /// Where the ComfyUI server is: the configured endpoint, else <c>ConnectionStrings:ComfyUi</c> (a Zen Garden intent
    /// included, which compose resolves), else <c>auto</c> to discover it. Both placements is a configuration error.
    /// </summary>
    internal static string Route(ComfyUiOptions options, IConfiguration? configuration)
    {
        ArgumentNullException.ThrowIfNull(options);
        var connection = configuration?.GetConnectionString(Constants.Configuration.ConnectionStringName)?.Trim();
        var endpoint = string.IsNullOrWhiteSpace(options.Endpoint) ? null : options.Endpoint.Trim();
        if (!string.IsNullOrWhiteSpace(connection) && endpoint is not null)
        {
            throw new InvalidOperationException(
                "ComfyUI placement is configured twice. Use ConnectionStrings:ComfyUi or " +
                "Koan:Ai:ComfyUi:Endpoint, not both.");
        }

        return endpoint ?? (string.IsNullOrWhiteSpace(connection) ? "auto" : connection);
    }

    /// <inheritdoc />
    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct) => Ask(ProbeClient(), route, ct);

    /// <summary>The one ComfyUI probe, for the node and for discovery: a GET of the system stats at
    /// <paramref name="route"/> through <paramref name="probe"/> (no retry, no key), once.</summary>
    internal static async ValueTask<ProbeResult> Ask(AdapterHttp probe, string route, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(probe);
        try
        {
            var http = probe.At(new Uri(route.TrimEnd('/') + "/"));
            using var request = new HttpRequestMessage(HttpMethod.Get, Constants.Discovery.SystemStatsPath.TrimStart('/'));
            using var response = await http.Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached("ComfyUI answered its system stats.");
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, $"Start ComfyUI at {route}, or configure the endpoint it listens on.");
        }
    }

    // The probe's client: no retry, no key, one connection pool for every route it is asked about.
    private AdapterHttp ProbeClient()
    {
        var http = Volatile.Read(ref _probe);
        if (http is null)
        {
            var created = AdapterHttp.Create(
                new HttpProfile { Timeout = Ai.Node.Timeout }, new Uri("http://localhost/"), credential: null, _graph.Time);
            http = Interlocked.CompareExchange(ref _probe, created, null) ?? created;
            if (!ReferenceEquals(http, created)) created.Dispose();
        }

        return http;
    }

    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var http = await HttpFor(request.InternalConnectionString, ct).ConfigureAwait(false);
        var checkpoint = !string.IsNullOrWhiteSpace(request.Model)
            ? request.Model.Trim()
            : _options.DefaultCheckpoint;
        var width = request.Width ?? _options.DefaultWidth;
        var height = request.Height ?? _options.DefaultHeight;
        var steps = request.Steps ?? _options.DefaultSteps;
        var cfg = request.Guidance ?? _options.DefaultGuidance;
        var seed = request.Seed ?? Random.Shared.NextInt64(0, int.MaxValue);
        var negative = request.Negative ?? "";

        string workflowJson;
        if (request.Reference is { Length: > 0 } referenceBytes)
        {
            var uploadedName = await UploadImage(http, referenceBytes, ct).ConfigureAwait(false);
            var denoise = request.ReferenceWeight is double weight
                ? Math.Clamp(1.0 - weight, 0.05, 1.0)
                : 0.65;
            var template = ResolveWorkflowTemplate(request.VendorOptions, _options.Img2ImgWorkflowJson, DefaultImg2ImgWorkflowTemplate);
            workflowJson = SubstituteWorkflow(
                template,
                prompt: request.Prompt,
                negative: negative,
                checkpoint: checkpoint,
                width: width,
                height: height,
                steps: steps,
                cfg: cfg,
                seed: seed,
                denoise: denoise,
                imageName: uploadedName);
        }
        else
        {
            var template = ResolveWorkflowTemplate(request.VendorOptions, _options.Txt2ImgWorkflowJson, DefaultTxt2ImgWorkflowTemplate);
            workflowJson = SubstituteWorkflow(
                template,
                prompt: request.Prompt,
                negative: negative,
                checkpoint: checkpoint,
                width: width,
                height: height,
                steps: steps,
                cfg: cfg,
                seed: seed,
                denoise: 1.0,
                imageName: "");
        }

        var (imageBytes, detectedFormat) = await ExecuteWorkflow(http, workflowJson, request.Format, ct).ConfigureAwait(false);
        return new ImagineResponse
        {
            Image = imageBytes,
            Format = detectedFormat,
            Model = checkpoint,
            Seed = seed,
            Width = width,
            Height = height
        };
    }

    public async Task<EditResponse> Edit(EditRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var http = await HttpFor(request.InternalConnectionString, ct).ConfigureAwait(false);
        var checkpoint = !string.IsNullOrWhiteSpace(request.Model)
            ? request.Model.Trim()
            : _options.DefaultCheckpoint;
        var uploadedName = await UploadImage(http, request.Image, ct).ConfigureAwait(false);
        var denoise = Math.Clamp(request.Strength ?? 0.75, 0.01, 1.0);
        var steps = TryGetVendorInt(request.VendorOptions, "steps") ?? _options.DefaultSteps;
        var cfg = TryGetVendorDouble(request.VendorOptions, "cfg") ?? _options.DefaultGuidance;
        var seed = TryGetVendorLong(request.VendorOptions, "seed") ?? Random.Shared.NextInt64(0, int.MaxValue);
        var negative = TryGetVendorString(request.VendorOptions, "negative") ?? "";

        var template = ResolveWorkflowTemplate(request.VendorOptions, _options.Img2ImgWorkflowJson, DefaultImg2ImgWorkflowTemplate);
        var workflowJson = SubstituteWorkflow(
            template,
            prompt: request.Instruction,
            negative: negative,
            checkpoint: checkpoint,
            width: _options.DefaultWidth,
            height: _options.DefaultHeight,
            steps: steps,
            cfg: cfg,
            seed: seed,
            denoise: denoise,
            imageName: uploadedName);

        var (imageBytes, detectedFormat) = await ExecuteWorkflow(http, workflowJson, request.Format, ct).ConfigureAwait(false);
        return new EditResponse
        {
            Image = imageBytes,
            Format = detectedFormat,
            Model = checkpoint
        };
    }

    public async Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
    {
        return await ListCheckpoints(await HttpFor(null, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
    }

    public async Task<AiSourceInspection> Inspect(
        AiSourceCandidate candidate,
        CancellationToken ct = default)
    {
        try
        {
            var http = await HttpFor(candidate.Endpoint, ct).ConfigureAwait(false);
            using var statsResp = await http.GetAsync(Constants.Discovery.SystemStatsPath.TrimStart('/'), ct).ConfigureAwait(false);
            statsResp.EnsureSuccessStatusCode();

            var statsJson = await statsResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string? version = null;
            using (var doc = JsonDocument.Parse(statsJson))
            {
                if (doc.RootElement.TryGetProperty("system", out var sys) &&
                    sys.ValueKind == JsonValueKind.Object &&
                    sys.TryGetProperty("comfyui_version", out var ver) &&
                    ver.ValueKind == JsonValueKind.String)
                {
                    version = ver.GetString();
                }
            }

            var checkpoints = await ListCheckpoints(http, ct).ConfigureAwait(false);
            return new AiSourceInspection
            {
                Provider = Type,
                Endpoint = candidate.Endpoint,
                Available = true,
                Version = version,
                VersionAvailable = !string.IsNullOrWhiteSpace(version),
                Models = checkpoints.Select(static m => m.Name).Where(static n => n.Length > 0).ToArray(),
                ModelsAvailable = checkpoints.Count > 0,
                Capabilities = new HashSet<string>(AiCapabilities.Of(this), StringComparer.OrdinalIgnoreCase)
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new AiSourceInspection
            {
                Provider = Type,
                Endpoint = candidate.Endpoint,
                Available = false,
                Capabilities = new HashSet<string>(AiCapabilities.Of(this), StringComparer.OrdinalIgnoreCase),
                Detail = ex.Message
            };
        }
    }

    private async Task<IReadOnlyList<AiModelDescriptor>> ListCheckpoints(HttpClient http, CancellationToken ct)
    {
        try
        {
            using var resp = await http.GetAsync(Constants.Adapter.CheckpointsPath.TrimStart('/'), ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return [];
            }

            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("CheckpointLoaderSimple", out var loader) ||
                !loader.TryGetProperty("input", out var input) ||
                !input.TryGetProperty("required", out var required) ||
                !required.TryGetProperty("ckpt_name", out var ckptSpec) ||
                ckptSpec.ValueKind != JsonValueKind.Array ||
                ckptSpec.GetArrayLength() == 0 ||
                ckptSpec[0].ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var models = new List<AiModelDescriptor>();
            foreach (var item in ckptSpec[0].EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name)
                {
                    models.Add(new AiModelDescriptor
                    {
                        Name = name,
                        Family = "checkpoint",
                        AdapterId = Id,
                        AdapterType = Type
                    });
                }
            }

            return models;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return [];
        }
    }

    private async Task<string> UploadImage(HttpClient http, byte[] imageBytes, CancellationToken ct)
    {
        var (mime, ext) = DetectImageFormat(imageBytes);
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(imageBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(mime);
        form.Add(fileContent, "image", $"koan_input.{ext}");

        using var resp = await http.PostAsync(Constants.Adapter.UploadImagePath.TrimStart('/'), form, ct).ConfigureAwait(false);
        var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            _logger.LogWarning("ComfyUI image upload failed ({Status}): {Body}", (int)resp.StatusCode, body);
            resp.EnsureSuccessStatusCode();
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("name", out var nameProp) &&
            nameProp.ValueKind == JsonValueKind.String &&
            nameProp.GetString() is { Length: > 0 } uploadedName)
        {
            return uploadedName;
        }

        throw new InvalidOperationException("ComfyUI /upload/image response did not include an uploaded filename.");
    }

    private async Task<(byte[] Bytes, ImageFormat Format)> ExecuteWorkflow(
        HttpClient http,
        string workflowJson,
        ImageFormat fallbackFormat,
        CancellationToken ct)
    {
        JsonNode workflowNode;
        try
        {
            workflowNode = JsonNode.Parse(workflowJson)
                           ?? throw new InvalidOperationException("ComfyUI workflow JSON parsed to null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException($"ComfyUI workflow JSON is invalid: {ex.Message}", ex);
        }

        var promptPayload = new JsonObject
        {
            ["prompt"] = workflowNode
        };

        using var content = new StringContent(promptPayload.ToJsonString(), Encoding.UTF8, "application/json");
        using var promptResp = await http.PostAsync(Constants.Adapter.PromptPath.TrimStart('/'), content, ct).ConfigureAwait(false);
        var promptBody = await promptResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!promptResp.IsSuccessStatusCode)
        {
            _logger.LogWarning("ComfyUI /prompt failed ({Status}): {Body}", (int)promptResp.StatusCode, promptBody);
            promptResp.EnsureSuccessStatusCode();
        }

        string promptId;
        using (var doc = JsonDocument.Parse(promptBody))
        {
            if (!doc.RootElement.TryGetProperty("prompt_id", out var idProp) ||
                idProp.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(idProp.GetString()))
            {
                throw new InvalidOperationException("ComfyUI /prompt response did not contain 'prompt_id'.");
            }

            promptId = idProp.GetString()!;
        }

        var timeout = TimeSpan.FromSeconds(Math.Max(1, _options.TimeoutSeconds));
        var pollInterval = TimeSpan.FromMilliseconds(Math.Max(10, _options.PollIntervalMs));
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        while (true)
        {
            timeoutCts.Token.ThrowIfCancellationRequested();

            try
            {
                using var historyResp = await http.GetAsync(
                    $"{Constants.Adapter.HistoryPath.TrimStart('/')}/{Uri.EscapeDataString(promptId)}",
                    timeoutCts.Token).ConfigureAwait(false);

                if (historyResp.IsSuccessStatusCode)
                {
                    var historyJson = await historyResp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                    if (TryExtractCompletedOutputImage(historyJson, promptId, out var imageRef, out var errorMessage))
                    {
                        if (errorMessage is not null)
                        {
                            throw new InvalidOperationException(
                                $"ComfyUI workflow '{promptId}' failed: {errorMessage}");
                        }

                        if (imageRef is not null)
                        {
                            var viewUrl = $"{Constants.Adapter.ViewPath.TrimStart('/')}?" +
                                          $"filename={Uri.EscapeDataString(imageRef.Filename)}&" +
                                          $"subfolder={Uri.EscapeDataString(imageRef.Subfolder)}&" +
                                          $"type={Uri.EscapeDataString(imageRef.Type)}";
                            using var viewResp = await http.GetAsync(viewUrl, timeoutCts.Token).ConfigureAwait(false);
                            viewResp.EnsureSuccessStatusCode();
                            var bytes = await viewResp.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
                            var format = MapFilenameToFormat(imageRef.Filename, fallbackFormat);
                            return (bytes, format);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException(
                    $"ComfyUI workflow '{promptId}' timed out after {timeout.TotalSeconds:F0}s.");
            }

            try
            {
                await Task.Delay(pollInterval, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException(
                    $"ComfyUI workflow '{promptId}' timed out after {timeout.TotalSeconds:F0}s.");
            }
        }
    }

    private static bool TryExtractCompletedOutputImage(
        string historyJson,
        string promptId,
        out OutputImageRef? imageRef,
        out string? errorMessage)
    {
        imageRef = null;
        errorMessage = null;

        using var doc = JsonDocument.Parse(historyJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Object ||
            !doc.RootElement.TryGetProperty(promptId, out var entry) ||
            entry.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (entry.TryGetProperty("status", out var status) &&
            status.ValueKind == JsonValueKind.Object &&
            status.TryGetProperty("status_str", out var statusStr) &&
            string.Equals(statusStr.GetString(), "error", StringComparison.OrdinalIgnoreCase))
        {
            errorMessage = status.TryGetProperty("messages", out var messages)
                ? messages.GetRawText()
                : "execution error";
            return true;
        }

        if (!entry.TryGetProperty("outputs", out var outputs) ||
            outputs.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        foreach (var nodeOutput in outputs.EnumerateObject())
        {
            if (nodeOutput.Value.ValueKind != JsonValueKind.Object ||
                !nodeOutput.Value.TryGetProperty("images", out var images) ||
                images.ValueKind != JsonValueKind.Array ||
                images.GetArrayLength() == 0)
            {
                continue;
            }

            var firstImage = images[0];
            if (firstImage.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var filename = firstImage.TryGetProperty("filename", out var fnProp) ? fnProp.GetString() : null;
            if (string.IsNullOrWhiteSpace(filename))
            {
                continue;
            }

            var subfolder = firstImage.TryGetProperty("subfolder", out var sfProp) ? sfProp.GetString() ?? "" : "";
            var type = firstImage.TryGetProperty("type", out var tpProp) ? tpProp.GetString() ?? "output" : "output";

            imageRef = new OutputImageRef(filename, subfolder, type);
            return true;
        }

        return false;
    }

    private static string ResolveWorkflowTemplate(
        IDictionary<string, object>? vendorOptions,
        string? configuredTemplate,
        string builtInTemplate)
    {
        if (vendorOptions is not null &&
            vendorOptions.TryGetValue("workflow", out var workflowOverride) &&
            workflowOverride is not null)
        {
            switch (workflowOverride)
            {
                case string str when !string.IsNullOrWhiteSpace(str):
                    return str;
                case JsonElement element when element.ValueKind == JsonValueKind.String:
                    if (element.GetString() is { Length: > 0 } jsonText)
                    {
                        return jsonText;
                    }
                    break;
                case JsonElement element when element.ValueKind == JsonValueKind.Object:
                    return element.GetRawText();
                case JsonNode node:
                    return node.ToJsonString();
                default:
                    return JsonSerializer.Serialize(workflowOverride);
            }
        }

        return !string.IsNullOrWhiteSpace(configuredTemplate)
            ? configuredTemplate
            : builtInTemplate;
    }

    private static string SubstituteWorkflow(
        string template,
        string prompt,
        string negative,
        string checkpoint,
        int width,
        int height,
        int steps,
        double cfg,
        long seed,
        double denoise,
        string imageName)
    {
        return template
            .Replace("{{PROMPT}}", EscapeJsonStringContent(prompt), StringComparison.Ordinal)
            .Replace("{{NEGATIVE}}", EscapeJsonStringContent(negative), StringComparison.Ordinal)
            .Replace("{{CHECKPOINT}}", EscapeJsonStringContent(checkpoint), StringComparison.Ordinal)
            .Replace("{{IMAGE}}", EscapeJsonStringContent(imageName), StringComparison.Ordinal)
            .Replace("{{WIDTH}}", width.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{HEIGHT}}", height.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{STEPS}}", steps.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{CFG}}", cfg.ToString("G", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{SEED}}", seed.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{{DENOISE}}", denoise.ToString("G", CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    private static string EscapeJsonStringContent(string? value)
    {
        var serialized = JsonSerializer.Serialize(value ?? "");
        return serialized.Length >= 2 ? serialized[1..^1] : "";
    }

    // The client for a call: the endpoint a request names, else the node's route once the node serves (first use waits
    // for it). A client handed in already bound to an address is the node's route.
    private async ValueTask<HttpClient> HttpFor(string? requestEndpoint, CancellationToken ct)
    {
        var connectionString = requestEndpoint;
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            if (_http.BaseAddress is not null) return _http;
            var node = _graph.Node(AiSourceSlot.NodeId(Id));
            await node.Ready(ct).ConfigureAwait(false);
            connectionString = node.Route ?? throw new InvalidOperationException(
                "The ComfyUI node serves without a route. Set ConnectionStrings:ComfyUi or Koan:Ai:ComfyUi:Endpoint " +
                "(for example \"http://localhost:8188\") to pin the server.");
        }

        var endpoint = EnsureTrailingSlash(connectionString);
        if (_http.BaseAddress is not null &&
            string.Equals(EnsureTrailingSlash(_http.BaseAddress.ToString()), endpoint, StringComparison.OrdinalIgnoreCase))
        {
            return _http;
        }

        var timeoutSeconds = _options.TimeoutSeconds > 0 ? _options.TimeoutSeconds : Constants.Defaults.TimeoutSeconds;
        return _endpointClients.GetOrAdd(endpoint, value => new HttpClient
        {
            BaseAddress = new Uri(value, UriKind.Absolute),
            Timeout = TimeSpan.FromSeconds(timeoutSeconds)
        });
    }

    private static string EnsureTrailingSlash(string url) => url.Trim().TrimEnd('/') + "/";

    private static (string Mime, string Extension) DetectImageFormat(byte[] bytes)
    {
        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            return ("image/png", "png");
        }

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return ("image/jpeg", "jpg");
        }

        if (bytes.Length >= 12 &&
            bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            return ("image/webp", "webp");
        }

        return ("image/png", "png");
    }

    private static ImageFormat MapFilenameToFormat(string filename, ImageFormat fallback)
    {
        if (filename.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) ||
            filename.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            return ImageFormat.Jpeg;
        }

        if (filename.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
        {
            return ImageFormat.WebP;
        }

        if (filename.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            return ImageFormat.Png;
        }

        return fallback;
    }

    private static int? TryGetVendorInt(IDictionary<string, object>? vendorOptions, string key)
    {
        if (vendorOptions is null || !vendorOptions.TryGetValue(key, out var raw) || raw is null)
        {
            return null;
        }

        return raw switch
        {
            int i => i,
            long l => (int)l,
            JsonElement el when el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val) => val,
            _ => int.TryParse(raw.ToString(), CultureInfo.InvariantCulture, out var parsed) ? parsed : null
        };
    }

    private static long? TryGetVendorLong(IDictionary<string, object>? vendorOptions, string key)
    {
        if (vendorOptions is null || !vendorOptions.TryGetValue(key, out var raw) || raw is null)
        {
            return null;
        }

        return raw switch
        {
            long l => l,
            int i => i,
            JsonElement el when el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var val) => val,
            _ => long.TryParse(raw.ToString(), CultureInfo.InvariantCulture, out var parsed) ? parsed : null
        };
    }

    private static double? TryGetVendorDouble(IDictionary<string, object>? vendorOptions, string key)
    {
        if (vendorOptions is null || !vendorOptions.TryGetValue(key, out var raw) || raw is null)
        {
            return null;
        }

        return raw switch
        {
            double d => d,
            float f => f,
            int i => i,
            JsonElement el when el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var val) => val,
            _ => double.TryParse(raw.ToString(), CultureInfo.InvariantCulture, out var parsed) ? parsed : null
        };
    }

    private static string? TryGetVendorString(IDictionary<string, object>? vendorOptions, string key)
    {
        if (vendorOptions is null || !vendorOptions.TryGetValue(key, out var raw) || raw is null)
        {
            return null;
        }

        return raw switch
        {
            string s => s,
            JsonElement el when el.ValueKind == JsonValueKind.String => el.GetString(),
            _ => raw.ToString()
        };
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        foreach (var client in _endpointClients.Values)
        {
            client.Dispose();
        }

        _endpointClients.Clear();
        _http.Dispose();
        Interlocked.Exchange(ref _probe, null)?.Dispose();
    }

    private sealed record OutputImageRef(string Filename, string Subfolder, string Type);
}
