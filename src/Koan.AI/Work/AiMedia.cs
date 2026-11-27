using System.Reflection;
using Koan.AI.Contracts.Options;

namespace Koan.AI;

public sealed record AiMediaArtifact(
    byte[] Data,
    string ContentType,
    string FileName,
    string? Model = null,
    string? RevisedPrompt = null,
    long? Seed = null);

public abstract class AiImage : IAiWork<object?, AiMediaArtifact>
{
    public virtual Task<AiMediaArtifact> RenderAsync(object? model = null, CancellationToken ct = default)
    {
        var type = GetType();
        var template = type.GetCustomAttribute<PromptAttribute>(inherit: true)?.Template;
        var attr = type.GetCustomAttribute<AiMediaAttribute>(inherit: true);
        var prompt = AiTemplateRenderer.Render(template, model)
            ?? throw new InvalidOperationException($"{type.Name} requires a [Prompt] template or a non-null input model.");

        var (width, height) = ResolveDimensions(attr?.AspectRatio);
        return Ai.ImagineArtifact(
            prompt,
            new ImagineOptions
            {
                Source = attr?.Source,
                Model = attr?.Model,
                Width = width,
                Height = height
            },
            ct);
    }

    public virtual async Task<AiMediaArtifact> EditAsync(byte[] sourceImage, object? model = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(sourceImage);
        var type = GetType();
        var template = type.GetCustomAttribute<PromptAttribute>(inherit: true)?.Template;
        var attr = type.GetCustomAttribute<AiMediaAttribute>(inherit: true);
        var prompt = AiTemplateRenderer.Render(template, model)
            ?? throw new InvalidOperationException($"{type.Name} requires a [Prompt] template or a non-null input model.");

        var edited = await Ai.Edit(
            sourceImage,
            prompt,
            new EditOptions
            {
                Source = attr?.Source,
                Model = attr?.Model
            },
            ct).ConfigureAwait(false);

        return new AiMediaArtifact(edited, "image/png", "image.png", attr?.Model, prompt);
    }

    private static (int? Width, int? Height) ResolveDimensions(string? aspectRatio) => aspectRatio?.Trim() switch
    {
        "1:1" => (1024, 1024),
        "16:9" => (1344, 768),
        "9:16" => (768, 1344),
        "4:3" => (1152, 896),
        "3:4" => (896, 1152),
        "3:2" => (1216, 832),
        "2:3" => (832, 1216),
        _ => (null, null)
    };
}

public abstract class AiImage<TIn> : AiImage, IAiWork<TIn, AiMediaArtifact>
{
    public virtual Task<AiMediaArtifact> RenderAsync(TIn model, CancellationToken ct = default)
        => base.RenderAsync(model, ct);

    public override Task<AiMediaArtifact> RenderAsync(object? model = null, CancellationToken ct = default)
        => model is TIn typed ? RenderAsync(typed, ct) : base.RenderAsync(model, ct);

    public virtual Task<AiMediaArtifact> EditAsync(byte[] sourceImage, TIn model, CancellationToken ct = default)
        => base.EditAsync(sourceImage, model, ct);

    public override Task<AiMediaArtifact> EditAsync(byte[] sourceImage, object? model = null, CancellationToken ct = default)
        => model is TIn typed ? EditAsync(sourceImage, typed, ct) : base.EditAsync(sourceImage, model, ct);
}

public static class AiImageExtensions
{
    extension<TImage>(TImage) where TImage : AiImage, new()
    {
        public static Task<AiMediaArtifact> Render(object? model = null, CancellationToken ct = default)
            => new TImage().RenderAsync(model, ct);

        public static Task<AiMediaArtifact> Edit(byte[] sourceImage, object? model = null, CancellationToken ct = default)
            => new TImage().EditAsync(sourceImage, model, ct);
    }
}

public abstract class AiSpeech : IAiWork<object?, AiMediaArtifact>
{
    public virtual Task<AiMediaArtifact> SpeakAsync(object? modelOrText = null, CancellationToken ct = default)
    {
        var type = GetType();
        var template = type.GetCustomAttribute<PromptAttribute>(inherit: true)?.Template;
        var attr = type.GetCustomAttribute<AiMediaAttribute>(inherit: true);
        var text = AiTemplateRenderer.Render(template, modelOrText)
            ?? throw new InvalidOperationException($"{type.Name} requires a [Prompt] template or a non-null text/model input.");

        return Ai.SpeakArtifact(
            text,
            new SpeakOptions
            {
                Source = attr?.Source,
                Model = attr?.Model,
                Voice = attr?.Voice
            },
            ct);
    }
}

public abstract class AiSpeech<TIn> : AiSpeech, IAiWork<TIn, AiMediaArtifact>
{
    public virtual Task<AiMediaArtifact> SpeakAsync(TIn model, CancellationToken ct = default)
        => base.SpeakAsync(model, ct);

    public override Task<AiMediaArtifact> SpeakAsync(object? modelOrText = null, CancellationToken ct = default)
        => modelOrText is TIn typed ? SpeakAsync(typed, ct) : base.SpeakAsync(modelOrText, ct);
}

public static class AiSpeechExtensions
{
    extension<TSpeech>(TSpeech) where TSpeech : AiSpeech, new()
    {
        public static Task<AiMediaArtifact> Speak(object? modelOrText = null, CancellationToken ct = default)
            => new TSpeech().SpeakAsync(modelOrText, ct);
    }
}
