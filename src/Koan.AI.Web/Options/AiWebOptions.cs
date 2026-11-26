namespace Koan.AI.Web.Options;

/// <summary>
/// Authorization, model management, and payload limits for <see cref="Controllers.AiController"/>.
/// Bound from <c>Koan:AI:Web</c>.
/// </summary>
public sealed class AiWebOptions
{
    public const string SectionPath = Constants.Configuration.Section;

    /// <summary>
    /// Whether AI HTTP endpoints (other than <c>/ai/health</c>) require an authenticated principal.
    /// <see langword="null"/> follows <see cref="KoanEnv.Gate"/> (allowed in Development/Test; required in Production).
    /// </summary>
    public bool? RequireAuthentication { get; set; }

    /// <summary>
    /// Explicit Production consent to allow anonymous callers when <see cref="RequireAuthentication"/> is <see langword="null"/>.
    /// Does not bypass authentication for model-management routes in Production.
    /// </summary>
    public bool AllowAnonymousInProduction { get; set; }

    /// <summary>
    /// Whether model-management routes (<c>install</c>, <c>refresh</c>, <c>flush</c>) are enabled.
    /// <see langword="null"/> allows them in Development/Test and disables them (<c>403 Problem</c>) in Production
    /// unless explicitly set to <see langword="true"/> AND authenticated.
    /// </summary>
    public bool? EnableModelManagement { get; set; }

    /// <summary>Optional ASP.NET Core authorization policy required for all non-health AI endpoints.</summary>
    public string? Policy { get; set; }

    /// <summary>Optional ASP.NET Core authorization policy required for model-management endpoints.</summary>
    public string? ModelManagementPolicy { get; set; }

    /// <summary>Maximum allowed upload size in bytes for <c>POST /ai/ocr</c>. Defaults to 10 MiB.</summary>
    public long MaxOcrFileBytes { get; set; } = 10 * 1024 * 1024;
}
