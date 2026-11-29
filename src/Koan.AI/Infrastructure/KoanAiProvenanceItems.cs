using Koan.Core.Hosting.Bootstrap;

namespace Koan.AI.Infrastructure;

internal static class KoanAiProvenanceItems
{
    internal static readonly ProvenanceItem AutoDiscoveryEnabled = new(
        "AiAutoDiscoveryEnabled",
        "Auto-Discovery Enabled",
        "Controls whether Koan.AI scans for adapters during boot.");

    internal static readonly ProvenanceItem AllowDiscoveryOutsideDevelopment = new(
        "AiAllowDiscoveryOutsideDevelopment",
        "Allow Discovery Outside Development",
        "Permits adapter discovery when the environment is not Development.");

    internal static readonly ProvenanceItem DefaultRoutingPolicy = new(
        "AiDefaultRoutingPolicy",
        "Default Routing Policy",
        "Pipeline policy used when no explicit AI route is supplied.");

    internal static readonly ProvenanceItem RetryEnabled = new(
        "AiRetryEnabled",
        "Transient Retry Enabled",
        "Whether hosted AI provider calls retry HTTP 429, 503, and 529 (Koan:Ai:Retry:Enabled).");

    internal static readonly ProvenanceItem RetryMaxAttempts = new(
        "AiRetryMaxAttempts",
        "Transient Retry Max Attempts",
        "Total sends per hosted AI provider request, including the first (Koan:Ai:Retry:MaxAttempts).");

    internal static readonly ProvenanceItem RetryMaxDelaySeconds = new(
        "AiRetryMaxDelaySeconds",
        "Transient Retry Max Delay",
        "Longest single wait in seconds before a retry; longer Retry-After values are capped (Koan:Ai:Retry:MaxDelaySeconds).");

    internal static readonly ProvenanceItem ConfiguredSources = new(
        "AiConfiguredSources",
        "Configured Sources",
        "List of AI sources explicitly declared under Koan:Ai:Sources.");

    internal static readonly ProvenanceItem ActiveRecipe = new(
        "AiActiveRecipe",
        "Active Recipe",
        "Named recipe providing per-category model bindings (Koan:Ai:ActiveRecipe).");

    internal static readonly ProvenanceItem CategoryRouting = new(
        "AiCategoryRouting",
        "Category Routing",
        "Per-category (Chat, Embed, Ocr) source and model configuration.");

    internal static readonly ProvenanceItem AdapterRoster = new(
        "AiAdapterRoster",
        "Adapter Roster",
        "Live AI adapters with capability flags and provisioning support.",
        false,
        false,
        null,
        null,
        null,
        new[] { "Koan.AI" });

    internal static readonly ProvenanceItem SourceMemberStatus = new(
        "AiSourceMemberStatus",
        "Source & Member Health",
        "Aggregated AI source health and member availability snapshot.",
        false,
        false,
        null,
        null,
        null,
        new[] { "Koan.AI" });

    internal static readonly ProvenanceItem Playbooks = new(
        "AiPlaybooks",
        "Discovered AI Playbooks",
        "Compile-time discovered AI playbooks with their input, output, work, and understand step types.",
        false,
        false,
        null,
        null,
        null,
        new[] { "Koan.AI" });
}
