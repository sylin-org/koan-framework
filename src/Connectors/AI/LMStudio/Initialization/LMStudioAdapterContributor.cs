using Koan.AI.Adapters.OpenAiWire;
using Koan.AI.Connector.LMStudio.Options;

namespace Koan.AI.Connector.LMStudio.Initialization;

internal sealed class LMStudioAdapterContributor()
    : OpenAiCompatibleProviderContributor<LMStudioAdapter, LMStudioOptions>(LMStudioAdapter.Profile);
