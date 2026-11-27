using Koan.Core.Hosting.Registry;

namespace Koan.AI.Initialization;

internal sealed class AiCompositionCatalog
{
    private int _configured;

    public AiCompositionCatalog(
        KeyValuePair<Type, Action>[] configurations,
        KoanRegistry.AiPlaybookDescriptor[] playbooks)
    {
        Configurations = configurations ?? [];
        Playbooks = playbooks ?? [];
    }

    public KeyValuePair<Type, Action>[] Configurations { get; }
    public KoanRegistry.AiPlaybookDescriptor[] Playbooks { get; }

    public void ApplyConfigurations()
    {
        if (Interlocked.Exchange(ref _configured, 1) != 0)
        {
            return;
        }

        foreach (var (_, configure) in Configurations)
        {
            configure();
        }
    }
}
