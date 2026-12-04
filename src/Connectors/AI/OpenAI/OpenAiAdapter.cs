using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using Koan.AI.Adapters;
using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Resilience;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Security;

namespace Koan.AI.Connector.OpenAI;

/// <summary>
/// Provider <c>openai</c> (Ai§2): the layer's OpenAI wire under <see cref="OpenAiDialect"/> serves chat, stream, tools,
/// strict schema, embeddings and the model listing. What is left here is OpenAI's own beside the wire: the image, edit,
/// transcription and speech routes, their answers, and the output fields <c>gpt-image</c> and <c>dall-e</c> differ in.
/// </summary>
internal sealed class OpenAiAdapter : OpenAiWireAdapterBase,
    INativeSchema, IEmbed, IAiModelCatalog, IImagine, IEdit, ITranscribe, ISpeak
{
    private const string GptImage = "gpt-image";
    private const string DallE = "dall-e";

    private readonly string _voice;

    /// <summary>The adapter for <paramref name="options"/>; its node, declared by the AI layer in
    /// <paramref name="graph"/>, holds the client, bound to the route and key with <paramref name="retry"/>.</summary>
    public OpenAiAdapter(OpenAiOptions options, AiRetryOptions retry, AdapterGraph graph)
        : this(OpenAiDialect.Row(options ?? throw new ArgumentNullException(nameof(options))), options, retry, graph)
    {
    }

    private OpenAiAdapter(OpenAiWireDialect dialect, OpenAiOptions options, AiRetryOptions retry, AdapterGraph graph)
        : base(dialect, Profile(dialect, options, retry), graph)
        => _voice = options.DefaultVoice;

    Task<AiEmbeddingsResponse> IEmbed.Embed(AiEmbeddingsRequest request, CancellationToken ct)
        => EmbedOnWire(request, ct);

    Task<IReadOnlyList<AiModelDescriptor>> IAiModelCatalog.ListModels(CancellationToken ct)
        => ListModelsOnWire(ct);

    /// <summary>A cloud source at the configured base, keyed from the options then <c>OPENAI_API_KEY</c> (R7, the one
    /// path); a custom base (a keyless proxy or compatible server) makes the key optional.</summary>
    private static AiProfile Profile(OpenAiWireDialect dialect, OpenAiOptions options, AiRetryOptions retry)
    {
        var route = dialect.Route(string.IsNullOrWhiteSpace(options.BaseUrl) ? Constants.Defaults.BaseUrl : options.BaseUrl);
        var custom = !string.Equals(route, Constants.Defaults.BaseUrl, StringComparison.OrdinalIgnoreCase);

        var models = new Dictionary<AiVerb, string>();
        void Serves(AiVerb verb, string? model)
        {
            if (!string.IsNullOrWhiteSpace(model)) models[verb] = model.Trim();
        }

        Serves(AiVerb.Chat, options.DefaultModel);
        Serves(AiVerb.Embed, options.EmbeddingModel);
        Serves(AiVerb.Imagine, options.ImageModel);
        Serves(AiVerb.Edit, options.ImageModel);
        Serves(AiVerb.Transcribe, options.TranscribeModel);
        Serves(AiVerb.Speak, options.SpeakModel);

        int? defaultDimension = models.TryGetValue(AiVerb.Embed, out var embedding) &&
                                dialect.Dimensions.TryGetValue(embedding, out var dimension) ? dimension : null;
        return Cloud(
            dialect,
            route,
            (custom ? CredentialResolver.Optional : new CredentialResolver())
                .FromOptions(Constants.Section + ":ApiKey", options.ApiKey)
                .FromEnvironment(Constants.EnvironmentVariables.ApiKey),
            retry,
            TimeSpan.FromSeconds(options.RequestTimeoutSeconds > 0 ? options.RequestTimeoutSeconds : Constants.Defaults.RequestTimeoutSeconds),
            options.Priority,
            models) with { DefaultLimits = LimitsFor(dialect, options.DefaultModel) with { Dimension = defaultDimension } };
    }

    public async Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(AiVerb.Imagine, request.Model);
        var payload = new JsonObject { ["model"] = model, ["prompt"] = request.Prompt };
        if (request.Width is > 0 && request.Height is > 0) payload["size"] = $"{request.Width.Value}x{request.Height.Value}";
        if (model.StartsWith(GptImage, StringComparison.OrdinalIgnoreCase)) payload["output_format"] = Extension(request.Format);
        else if (model.StartsWith(DallE, StringComparison.OrdinalIgnoreCase)) payload["response_format"] = "b64_json";
        VendorOptionsOverlay.Apply(payload, VendorOptionsOverlay.Elements(request.VendorOptions, Id), Id);

        var http = Call(request.InternalConnectionString);
        using var response = await http.Send(
            HttpMethod.Post, Constants.Adapter.ImagesGenerationsPath, payload, OpenAiJson.Default.JsonObject, RetryScope.Safe, ct: ct)
            .ConfigureAwait(false);
        var image = First(await Read(response, OpenAiJson.Default.OpenAiImages, ct).ConfigureAwait(false));
        return new ImagineResponse
        {
            Image = await Bytes(http, image, ct).ConfigureAwait(false),
            Format = request.Format,
            Model = model,
            Seed = request.Seed,
            Width = request.Width,
            Height = request.Height,
            RevisedPrompt = image.RevisedPrompt
        };
    }

    public async Task<EditResponse> Edit(EditRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(AiVerb.Edit, request.Model);
        var extension = Extension(request.Format);
        var mime = "image/" + extension;

        using var form = new MultipartFormDataContent
        {
            { new StringContent(model), "model" },
            { new StringContent(request.Instruction), "prompt" },
            { File(request.Image, mime), "image", $"image.{extension}" }
        };
        if (request.Mask is { Length: > 0 } mask) form.Add(File(mask, mime), "mask", $"mask.{extension}");
        if (model.StartsWith(DallE, StringComparison.OrdinalIgnoreCase)) form.Add(new StringContent("b64_json"), "response_format");

        var http = Call(request.InternalConnectionString);
        using var message = new HttpRequestMessage(HttpMethod.Post, Constants.Adapter.ImagesEditsPath) { Content = form };
        using var response = await http.Send(message, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        var image = First(await Read(response, OpenAiJson.Default.OpenAiImages, ct).ConfigureAwait(false));
        return new EditResponse { Image = await Bytes(http, image, ct).ConfigureAwait(false), Format = request.Format, Model = model };
    }

    public async Task<TranscribeResponse> Transcribe(TranscribeRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(AiVerb.Transcribe, request.Model);
        var (mime, name) = Audio(request.Audio);
        // Only whisper answers verbose_json, which carries the segments.
        var verbose = (request.Timestamps == true || request.Format == TranscriptFormat.Segments) &&
                      model.Contains("whisper", StringComparison.OrdinalIgnoreCase);

        using var form = new MultipartFormDataContent
        {
            { File(request.Audio, mime), "file", name },
            { new StringContent(model), "model" }
        };
        if (!string.IsNullOrWhiteSpace(request.Language)) form.Add(new StringContent(request.Language), "language");
        form.Add(new StringContent(verbose ? "verbose_json" : "json"), "response_format");

        using var message = new HttpRequestMessage(HttpMethod.Post, Constants.Adapter.AudioTranscriptionsPath) { Content = form };
        using var response = await Call(request.InternalConnectionString).Send(message, RetryScope.Safe, ct: ct).ConfigureAwait(false);
        var transcript = await Read(response, OpenAiJson.Default.OpenAiTranscript, ct).ConfigureAwait(false);
        return new TranscribeResponse
        {
            Text = transcript.Text ?? "",
            Language = transcript.Language ?? request.Language,
            Duration = transcript.Duration is double seconds ? TimeSpan.FromSeconds(seconds) : null,
            Model = model,
            Segments = transcript.Segments is { Count: > 0 } segments
                ? segments.Select(static segment => new TranscribeSegment
                {
                    Text = segment.Text ?? "",
                    Start = TimeSpan.FromSeconds(segment.Start),
                    End = TimeSpan.FromSeconds(segment.End)
                }).ToArray()
                : null
        };
    }


    public async Task<SpeakResponse> Speak(SpeakRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var model = ModelOf(AiVerb.Speak, request.Model);
        var voice = string.IsNullOrWhiteSpace(request.Voice) ? _voice : request.Voice;
        var payload = new JsonObject
        {
            ["model"] = model,
            ["input"] = request.Text,
            ["voice"] = voice,
            ["response_format"] = request.Format switch
            {
                AudioFormat.Wav => "wav",
                AudioFormat.Flac => "flac",
                AudioFormat.Ogg => "opus",
                _ => "mp3"
            }
        };
        if (request.Speed is double speed) payload["speed"] = speed;
        if (!string.IsNullOrWhiteSpace(request.Style)) payload["instructions"] = request.Style;
        VendorOptionsOverlay.Apply(payload, VendorOptionsOverlay.Elements(request.VendorOptions, Id), Id);

        using var response = await Call(request.InternalConnectionString).Send(
            HttpMethod.Post, Constants.Adapter.AudioSpeechPath, payload, OpenAiJson.Default.JsonObject, RetryScope.Safe, ct: ct)
            .ConfigureAwait(false);
        return new SpeakResponse
        {
            Audio = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false),
            Format = request.Format,
            Model = model,
            Voice = voice
        };
    }


    // An answer with no image is InvalidResponse (Ai§3 Empty answer).
    private OpenAiImage First(OpenAiImages answer)
        => answer.Data is { Count: > 0 } images ? images[0] : throw AiFailure.Empty(Id, "OpenAI answered with no image.");

    private async Task<byte[]> Bytes(AdapterHttp http, OpenAiImage image, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(image.Base64)) return Convert.FromBase64String(image.Base64);
        if (string.IsNullOrWhiteSpace(image.Url)) throw AiFailure.Empty(Id, "OpenAI answered an image with neither b64_json nor url.");

        // A signed link on another origin: it is sent no credential, and a failed download is never captured.
        using var download = new HttpRequestMessage(HttpMethod.Get, new Uri(image.Url, UriKind.Absolute));
        using var response = await http.Send(download, RetryScope.Safe, neverCapture: true, ct: ct).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }

    private static ByteArrayContent File(byte[] bytes, string mime)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(mime);
        return content;
    }

    // The format as OpenAI spells it: the output_format value, the image subtype and the file extension alike.
    private static string Extension(ImageFormat format) => format switch
    {
        ImageFormat.Jpeg => "jpeg",
        ImageFormat.WebP => "webp",
        _ => "png"
    };

    // The audio container by its magic number (RIFF, OggS, fLaC, ID3 or an MP3 frame sync); WAV when unknown.
    private static (string Mime, string FileName) Audio(ReadOnlySpan<byte> audio) => audio switch
    {
        [(byte)'O', (byte)'g', (byte)'g', (byte)'S', ..] => ("audio/ogg", "audio.ogg"),
        [(byte)'f', (byte)'L', (byte)'a', (byte)'C', ..] => ("audio/flac", "audio.flac"),
        [(byte)'I', (byte)'D', (byte)'3', _, ..] => ("audio/mpeg", "audio.mp3"),
        [0xFF, var sync, _, _, ..] when (sync & 0xE0) == 0xE0 => ("audio/mpeg", "audio.mp3"),
        _ => ("audio/wav", "audio.wav")
    };
}
