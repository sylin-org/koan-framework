using System;
using System.Collections.Generic;
using Koan.AI.Resilience;
using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LMStudio.Infrastructure;
using Koan.AI.Connector.LMStudio.Options;
using Koan.AI.Contracts;
using Koan.Core.Nodes;
using Microsoft.Extensions.Configuration;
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
        ThrowOnEmptyEmbeddings = false,
        ConnectionStringName = "LMStudio",
        ConfigurationSection = Constants.Section,
        DefaultLimits = new() { Constrains = true }
    };

    public LMStudioAdapter(
        ILogger<LMStudioAdapter> logger,
        AdapterGraph graph,
        LMStudioOptions options,
        IConfiguration? configuration,
        AiRetryOptions retry)
        : base(logger, Profile, graph, options, configuration, retry)
    {
    }
}
