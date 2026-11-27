using System;
using System.Collections.Generic;
using System.Net.Http;
using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LlamaCpp.Infrastructure;
using Koan.AI.Connector.LlamaCpp.Options;
using Koan.AI.Contracts;
using Koan.Core.Adapters;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.LlamaCpp;

internal sealed class LlamaCppAdapter : OpenAiCompatibleAdapterBase
{
    internal static readonly OpenAiCompatibleAdapterProfile Profile = new()
    {
        Type = Constants.Adapter.Type,
        DisplayName = "llama.cpp (llama-server) AI Provider",
        ProductLabel = "llama.cpp",
        HealthProbePath = Constants.Discovery.HealthPath,
        GateChatAndEmbedOnReadiness = true,
        ThrowOnEmptyEmbeddings = true,
        ConnectionStringName = "LlamaCpp",
        ConfigurationSection = Constants.Section,
        // llama-server's portable surface is the OpenAI-compatible one; tools stay undeclared (template-dependent),
        // and there is no model manager to claim Pull/ModelRemove.
        Capabilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiCapability.Chat,
            AiCapability.Embed,
            AiCapability.Streaming,
            AiCapability.JsonMode,
            AiCapability.JsonSchema,
            AiCapability.ModelList,
            AiCapability.ServeGGUF,
        }
    };

    public LlamaCppAdapter(
        HttpClient http,
        ILogger<LlamaCppAdapter> logger,
        AdaptersReadinessOptions? readinessDefaults = null,
        LlamaCppOptions? resolvedOptions = null)
        : base(http, logger, Profile, readinessDefaults, resolvedOptions ?? new LlamaCppOptions())
    {
    }
}
