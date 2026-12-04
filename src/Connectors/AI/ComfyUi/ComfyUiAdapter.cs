using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Koan.AI.Catalog;
using Koan.AI.Connector.ComfyUi.Infrastructure;
using Koan.AI.Connector.ComfyUi.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.AI.Streaming;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;

namespace Koan.AI.Connector.ComfyUi;

/// <summary>The native ComfyUI workflow protocol over the source node's bound HTTP client.</summary>
internal sealed partial class ComfyUiAdapter : IImagine, IEdit, IAiModelCatalog, IAdapterProbe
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

    private static readonly FailureMap Failures = new(
        ("invalid_prompt", AdapterFailureKind.InvalidRequest),
        ("prompt_no_outputs", AdapterFailureKind.InvalidRequest),
        ("prompt_outputs_failed_validation", AdapterFailureKind.InvalidRequest));

    private readonly AdapterGraph _graph;
    private readonly ComfyUiOptions _options;
    private readonly TimeSpan _jobTimeout;
    private readonly RetrySchedule _poll;

    public ComfyUiAdapter(
        AdapterGraph graph, ComfyUiOptions options, AiRetryOptions retry, IConfiguration? configuration = null)
    {
        _graph = graph;
        _options = options;
        _jobTimeout = TimeSpan.FromSeconds(Math.Max(1, options.TimeoutSeconds));
        var pollInterval = TimeSpan.FromMilliseconds(Math.Max(Constants.Defaults.MinimumPollIntervalMs, options.PollIntervalMs));
        _poll = new RetrySchedule { FirstDelay = pollInterval, MaxDelay = pollInterval, Factor = 1 };
        var requestTimeout = TimeSpan.FromSeconds(options.TimeoutSeconds > 0 ? options.TimeoutSeconds : Constants.Defaults.TimeoutSeconds);
        var probeTimeout = TimeSpan.FromSeconds(Math.Min(15, Math.Max(1, options.TimeoutSeconds > 0 ? options.TimeoutSeconds : 15)));
        Ai = new AiProfile
        {
            Transport = AiTransport.Local,
            Priority = options.Priority,
            Usage = UsageShape.None,
            Routes = Route(options, configuration, out var misconfigured) is { } route ? [route] : [],
            RouteSetting = Constants.Configuration.Endpoint,
            Misconfigured = misconfigured,
            Node = new AdapterProfile
            {
                Credential = CredentialResolver.NoneExpected,
                Timeout = probeTimeout,
                Http = AiFailure.Profile(Constants.Adapter.Type, Constants.Adapter.SetupHint, retry, requestTimeout, Failures, ComfyUiJson.ErrorCodes)
            },
            DefaultModels = string.IsNullOrWhiteSpace(options.DefaultCheckpoint)
                ? new Dictionary<AiVerb, string>()
                : new Dictionary<AiVerb, string>
                {
                    [AiVerb.Imagine] = options.DefaultCheckpoint.Trim(),
                    [AiVerb.Edit] = options.DefaultCheckpoint.Trim()
                }
        };
    }

    public string Id => Constants.Adapter.Type;
    public string Name => Constants.Adapter.Name;
    public string Type => Constants.Adapter.Type;

    public AiProfile Ai { get; }

    /// <summary>
    /// Where the ComfyUI server is: the configured endpoint, else <c>ConnectionStrings:ComfyUi</c> (a Zen Garden intent
    /// included, which compose resolves), else <c>auto</c> to discover it. Both placements is a configuration problem,
    /// which leaves no route and says why in <paramref name="misconfigured"/> (compose makes it the node's verdict).
    /// </summary>
    internal static string? Route(
        ComfyUiOptions options,
        IConfiguration? configuration,
        out (string Message, string Correction)? misconfigured)
    {
        ArgumentNullException.ThrowIfNull(options);
        misconfigured = null;
        var connection = configuration?.GetConnectionString(Constants.Configuration.ConnectionStringName)?.Trim();
        var endpoint = string.IsNullOrWhiteSpace(options.Endpoint) ? null : options.Endpoint.Trim();
        if (!string.IsNullOrWhiteSpace(connection) && endpoint is not null)
        {
            misconfigured = ($"ComfyUI placement is configured twice: ConnectionStrings:ComfyUi and {Constants.Configuration.Endpoint} both name a server.",
                $"Use ConnectionStrings:ComfyUi or {Constants.Configuration.Endpoint}, not both.");
            return null;
        }

        return endpoint ?? (string.IsNullOrWhiteSpace(connection) ? "auto" : connection);
    }

    /// <inheritdoc />
    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            return await Ask(Http(), route, ct).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, Constants.Adapter.SetupHint);
        }
    }

    /// <summary>The one ComfyUI probe, for the node and for discovery: a GET of the system stats at
    /// <paramref name="route"/> through <paramref name="probe"/> (no retry, no key), once.</summary>
    internal static async ValueTask<ProbeResult> Ask(AdapterHttp probe, string route, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(probe);
        try
        {
            var http = probe.At(Base(route));
            using var request = new HttpRequestMessage(HttpMethod.Get, Constants.Discovery.SystemStatsPath.TrimStart('/'));
            using var response = await http.Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
            return ProbeResult.Reached("ComfyUI answered its system stats.");
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, Constants.Adapter.SetupHint);
        }
    }

    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var http = Http(request.InternalConnectionString);
        var checkpoint = AiModelCatalog.Resolve(this, AiVerb.Imagine, request.Model);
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

        var http = Http(request.InternalConnectionString);
        var checkpoint = AiModelCatalog.Resolve(this, AiVerb.Edit, request.Model);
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
        using var request = new HttpRequestMessage(HttpMethod.Get, Constants.Adapter.CheckpointsPath);
        using var response = await Http().Send(request, ct: ct).ConfigureAwait(false);
        using var listing = await ReadObject(response, "checkpoint listing", ct).ConfigureAwait(false);
        var names = Property(Property(Property(Property(listing.RootElement, "CheckpointLoaderSimple"), "input"),
            "required"), "ckpt_name");
        if (names.ValueKind != JsonValueKind.Array || names.GetArrayLength() == 0 || names[0].ValueKind != JsonValueKind.Array)
            throw AiFailure.Empty(Id, "ComfyUI returned a checkpoint listing without the ckpt_name choices.");

        var models = new List<AiModelDescriptor>();
        foreach (var name in names[0].EnumerateArray())
        {
            if (Text(name) is not { } checkpoint)
                throw AiFailure.Empty(Id, "ComfyUI returned a checkpoint listing with an invalid filename.");

            models.Add(new AiModelDescriptor { Name = checkpoint, Family = "checkpoint", AdapterId = Id, AdapterType = Type });
        }

        return models;
    }

    private async Task<string> UploadImage(AdapterHttp http, byte[] imageBytes, CancellationToken ct)
    {
        var mime = AiMedia.Sniff(imageBytes) switch
        {
            "image/jpeg" => (Type: "image/jpeg", Extension: "jpg"),
            "image/webp" => (Type: "image/webp", Extension: "webp"),
            "image/gif" => (Type: "image/gif", Extension: "gif"),
            _ => (Type: "image/png", Extension: "png")
        };
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(imageBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(mime.Type);
        form.Add(fileContent, Constants.Adapter.UploadImageField, $"koan_input.{mime.Extension}");
        using var request = new HttpRequestMessage(HttpMethod.Post, Constants.Adapter.UploadImagePath) { Content = form };
        using var response = await http.Send(request, RetryScope.Never, ct: ct).ConfigureAwait(false);
        using var answer = await ReadObject(response, "image upload", ct).ConfigureAwait(false);
        return Text(Property(answer.RootElement, "name"))
            ?? throw AiFailure.Empty(Id, "ComfyUI's image upload response did not include a filename.");
    }

    private async Task<(byte[] Bytes, ImageFormat Format)> ExecuteWorkflow(
        AdapterHttp http, string workflowJson, ImageFormat fallbackFormat, CancellationToken ct)
    {
        var promptId = await Submit(http, workflowJson, ct).ConfigureAwait(false);
        var historyPath = $"{Constants.Adapter.HistoryPath}/{Uri.EscapeDataString(promptId)}";
        // The job deadline starts after submission and includes both polling and downloading the image.
        using var deadline = new CancellationTokenSource(_jobTimeout, _graph.Time);
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        var job = stopping.Token;
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, historyPath);
                using var response = await http.Send(request, ct: job).ConfigureAwait(false);
                using var history = await ReadObject(response, "workflow history", job).ConfigureAwait(false);
                if (history.RootElement.TryGetProperty(promptId, out var completed))
                    return await Download(http, OutputOf(completed), fallbackFormat, job).ConfigureAwait(false);

                await Task.Delay(_poll.Delay(attempt)!.Value, _graph.Time, job).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        {
            throw new AdapterFailureException(AdapterFailureKind.Timeout, nativeCode: null, retrySafe: false,
                $"The ComfyUI job exceeded the configured {_jobTimeout.TotalSeconds:G} second deadline. " +
                "Check the job on the server or raise Koan:Ai:ComfyUi:TimeoutSeconds.",
                nodeId: AiFailure.NodeIdOf(Id));
        }
    }

    private async Task<string> Submit(AdapterHttp http, string workflowJson, CancellationToken ct)
    {
        JsonObject workflow;
        try
        {
            workflow = JsonNode.Parse(workflowJson) as JsonObject ?? throw new JsonException();
        }
        catch (JsonException)
        {
            throw new AdapterFailureException(AdapterFailureKind.InvalidRequest, nativeCode: null, retrySafe: false,
                "The rendered ComfyUI workflow must be a JSON object. Check the workflow template and its placeholders.",
                nodeId: AiFailure.NodeIdOf(Id));
        }

        using var response = await http.Send(
            HttpMethod.Post, Constants.Adapter.PromptPath, new JsonObject { ["prompt"] = workflow },
            ComfyUiJson.Default.JsonObject, RetryScope.Never, ct: ct).ConfigureAwait(false);
        using var answer = await ReadObject(response, "workflow submission", ct).ConfigureAwait(false);
        return Text(Property(answer.RootElement, "prompt_id"))
            ?? throw AiFailure.Empty(Id, "ComfyUI's workflow submission response did not include a prompt_id.");
    }

    // ComfyUI writes only finished jobs to history. An entry can be terminal even with no image.
    private OutputImageRef OutputOf(JsonElement completed)
    {
        var status = Text(Property(Property(completed, "status"), "status_str"));
        if (string.Equals(status, Constants.Adapter.ExecutionError, StringComparison.OrdinalIgnoreCase))
        {
            throw new AdapterFailureException(Failures.Classify(status), Constants.Adapter.ExecutionError, retrySafe: false,
                "ComfyUI reports a failed workflow. Check the job and the required nodes in ComfyUI.",
                nodeId: AiFailure.NodeIdOf(Id));
        }

        var outputs = Property(completed, "outputs");
        if (outputs.ValueKind == JsonValueKind.Object)
        {
            foreach (var node in outputs.EnumerateObject())
            {
                var images = Property(node.Value, "images");
                if (images.ValueKind != JsonValueKind.Array) continue;

                foreach (var image in images.EnumerateArray())
                {
                    if (Text(Property(image, "filename")) is { } filename)
                        return new OutputImageRef(filename, Text(Property(image, "subfolder")) ?? "",
                            Text(Property(image, "type")) ?? Constants.Adapter.OutputImageType);
                }
            }
        }

        throw AiFailure.Empty(Id, "The ComfyUI workflow finished without an image. Include an image output in the workflow.");
    }

    private async Task<(byte[] Bytes, ImageFormat Format)> Download(
        AdapterHttp http, OutputImageRef image, ImageFormat fallback, CancellationToken ct)
    {
        var path = $"{Constants.Adapter.ViewPath}?filename={Uri.EscapeDataString(image.Filename)}" +
                   $"&subfolder={Uri.EscapeDataString(image.Subfolder)}&type={Uri.EscapeDataString(image.Type)}";
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await http.Send(request, ct: ct).ConfigureAwait(false);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        if (bytes.Length == 0) throw AiFailure.Empty(Id, "ComfyUI returned an empty output image.");

        var format = AiMedia.Sniff(bytes) switch
        {
            "image/jpeg" => ImageFormat.Jpeg,
            "image/webp" => ImageFormat.WebP,
            "image/png" => ImageFormat.Png,
            _ => MapFilenameToFormat(image.Filename, fallback)
        };
        return (bytes, format);
    }

    private async Task<JsonDocument> ReadObject(HttpResponseMessage response, string operation, CancellationToken ct)
    {
        try
        {
            await using var content = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            var document = await JsonDocument.ParseAsync(content, cancellationToken: ct).ConfigureAwait(false);
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document;

            document.Dispose();
        }
        catch (JsonException)
        {
            // The response body may carry workflow contents. Keep it out of diagnostics.
        }

        throw AiFailure.Empty(Id, $"ComfyUI's {operation} did not return a JSON object.");
    }

    private static JsonElement Property(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement value)
        => value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;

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
                    throw new AdapterFailureException(
                        AdapterFailureKind.InvalidRequest,
                        "invalid_workflow",
                        retrySafe: false,
                        "ComfyUI workflow overrides must be a JSON string, JsonElement, or JsonNode.",
                        nodeId: AiFailure.NodeIdOf(Constants.Adapter.Type));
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
        string? checkpoint,
        int width,
        int height,
        int steps,
        double cfg,
        long seed,
        double denoise,
        string imageName)
    {
        return Placeholder().Replace(template, match => match.Value switch
        {
            "{{PROMPT}}" => EscapeJsonStringContent(prompt),
            "{{NEGATIVE}}" => EscapeJsonStringContent(negative),
            "{{CHECKPOINT}}" => EscapeJsonStringContent(checkpoint),
            "{{IMAGE}}" => EscapeJsonStringContent(imageName),
            "{{WIDTH}}" => width.ToString(CultureInfo.InvariantCulture),
            "{{HEIGHT}}" => height.ToString(CultureInfo.InvariantCulture),
            "{{STEPS}}" => steps.ToString(CultureInfo.InvariantCulture),
            "{{CFG}}" => cfg.ToString("G", CultureInfo.InvariantCulture),
            "{{SEED}}" => seed.ToString(CultureInfo.InvariantCulture),
            "{{DENOISE}}" => denoise.ToString("G", CultureInfo.InvariantCulture),
            _ => match.Value
        });
    }

    [GeneratedRegex(@"\{\{[A-Z]+\}\}")]
    private static partial Regex Placeholder();

    private static string EscapeJsonStringContent(string? value)
        => JsonSerializer.Serialize(value ?? "", ComfyUiJson.Default.String)[1..^1];

    // At validation the node already owns the client. Public operations wait for readiness in the AI layer.
    private AdapterHttp Http(string? endpoint = null)
    {
        var node = _graph.Node(AiSourceSlot.NodeId(Id));
        var http = node.Http ?? throw new AdapterFailureException(AdapterFailureKind.Unreachable, nativeCode: null,
            retrySafe: false, Constants.Adapter.SetupHint, nodeId: node.Id);
        return http.At(Base(string.IsNullOrWhiteSpace(endpoint) ? http.Route.AbsoluteUri : endpoint));
    }

    private static Uri Base(string route) => new(route.Trim().TrimEnd('/') + "/", UriKind.Absolute);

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

    private sealed record OutputImageRef(string Filename, string Subfolder, string Type);
}
