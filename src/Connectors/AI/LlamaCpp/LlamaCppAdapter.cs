using System;
using System.Collections.Generic;
using Koan.AI.Resilience;
using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LlamaCpp.Infrastructure;
using Koan.AI.Connector.LlamaCpp.Options;
using Koan.AI.Contracts;
using Koan.Core.Nodes;
using Microsoft.Extensions.Configuration;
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
        ThrowOnEmptyEmbeddings = true,
        ConnectionStringName = "LlamaCpp",
        ConfigurationSection = Constants.Section,
        // llama-server's portable surface is the OpenAI-compatible one; tools stay unclaimed (template-dependent),
        // and there is no model manager.
        DefaultLimits = new() { Constrains = true }
    };

    public LlamaCppAdapter(
        ILogger<LlamaCppAdapter> logger,
        AdapterGraph graph,
        LlamaCppOptions options,
        IConfiguration? configuration,
        AiRetryOptions retry)
        : base(logger, Profile, graph, options, configuration, retry)
    {
    }
}
