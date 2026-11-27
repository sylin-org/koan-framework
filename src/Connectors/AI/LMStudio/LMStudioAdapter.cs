using System;
using System.Collections.Generic;
using System.Net.Http;
using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LMStudio.Infrastructure;
using Koan.AI.Connector.LMStudio.Options;
using Koan.AI.Contracts;
using Koan.Core.Adapters;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.LMStudio;

internal sealed class LMStudioAdapter : OpenAiCompatibleAdapterBase
{
    internal static readonly OpenAiCompatibleAdapterProfile Profile = new()
    {
        Type = Constants.Adapter.Type,
        DisplayName = "LM Studio AI Provider",
        ProductLabel = "LM Studio",
        HealthProbePath = null,
        GateChatAndEmbedOnReadiness = false,
        ThrowOnEmptyEmbeddings = false,
        ConnectionStringName = "LMStudio",
        ConfigurationSection = Constants.Section,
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

    public LMStudioAdapter(
        HttpClient http,
        ILogger<LMStudioAdapter> logger,
        AdaptersReadinessOptions? readinessDefaults = null,
        LMStudioOptions? resolvedOptions = null)
        : base(http, logger, Profile, readinessDefaults, resolvedOptions ?? new LMStudioOptions())
    {
    }
}
