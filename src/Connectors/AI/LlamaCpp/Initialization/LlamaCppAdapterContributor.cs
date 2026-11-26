using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LlamaCpp.Options;

namespace Koan.AI.Connector.LlamaCpp.Initialization;

internal sealed class LlamaCppAdapterContributor()
    : OpenAiCompatibleProviderContributor<LlamaCppAdapter, LlamaCppOptions>(LlamaCppAdapter.Profile);
