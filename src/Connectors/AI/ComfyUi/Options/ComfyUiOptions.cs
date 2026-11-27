using Koan.AI.Connector.ComfyUi.Infrastructure;

namespace Koan.AI.Connector.ComfyUi.Options;

/// <summary>
/// Configuration options for the ComfyUI image generation and editing connector, bound at <c>Koan:Ai:ComfyUi</c>.
/// </summary>
public sealed class ComfyUiOptions
{
    /// <summary>
    /// Explicit ComfyUI endpoint URL (falls back to <c>ConnectionStrings:ComfyUi</c> or auto-discovery on port 8188).
    /// </summary>
    public string? Endpoint { get; set; }

    /// <summary>
    /// Default checkpoint filename used when a request does not specify a model.
    /// </summary>
    public string DefaultCheckpoint { get; set; } = Constants.Defaults.Checkpoint;

    /// <summary>
    /// Default image width in pixels.
    /// </summary>
    public int DefaultWidth { get; set; } = Constants.Defaults.Width;

    /// <summary>
    /// Default image height in pixels.
    /// </summary>
    public int DefaultHeight { get; set; } = Constants.Defaults.Height;

    /// <summary>
    /// Default sampling steps.
    /// </summary>
    public int DefaultSteps { get; set; } = Constants.Defaults.Steps;

    /// <summary>
    /// Default CFG guidance scale.
    /// </summary>
    public double DefaultGuidance { get; set; } = Constants.Defaults.Guidance;

    /// <summary>
    /// History polling interval in milliseconds.
    /// </summary>
    public int PollIntervalMs { get; set; } = Constants.Defaults.PollIntervalMs;

    /// <summary>
    /// Workflow execution timeout in seconds.
    /// </summary>
    public int TimeoutSeconds { get; set; } = Constants.Defaults.TimeoutSeconds;

    /// <summary>
    /// Optional custom ComfyUI API workflow JSON template for text-to-image generation.
    /// </summary>
    public string? Txt2ImgWorkflowJson { get; set; }

    /// <summary>
    /// Optional custom ComfyUI API workflow JSON template for image-to-image editing.
    /// </summary>
    public string? Img2ImgWorkflowJson { get; set; }

    /// <summary>
    /// Source election priority (higher wins). Defaults to 55 (local GPU preference).
    /// </summary>
    public int Priority { get; set; } = Constants.Defaults.Priority;
}
