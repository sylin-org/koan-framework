using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
using Koan.AI.Initialization;
using Koan.AI.Pillars;
using Koan.Core.Diagnostics;
using Koan.Core.Logging;
using Koan.Core.Provenance;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Infrastructure;

/// <summary>
/// Projects the adapter and source decisions compiled by <c>AiModule.Start</c> into live provenance.
/// </summary>
internal sealed class AiProvenancePublisher(
    IAiAdapterRegistry adapters,
    IAiSourceRegistry sources,
    IProvenanceRegistry? provenance = null,
    ILogger<AiProvenancePublisher>? logger = null,
    AiCompositionCatalog? catalog = null,
    IKoanRuntimeFactRecorder? facts = null,
    IAiEndpointCatalog? endpointCatalog = null)
{
    public Task Publish(CancellationToken cancellationToken)
        => PublishCore(cancellationToken, emitBootInfo: false);

    internal Task PublishStartup(CancellationToken cancellationToken)
        => PublishCore(cancellationToken, emitBootInfo: true);

    private async Task PublishCore(CancellationToken cancellationToken, bool emitBootInfo)
    {
        try
        {
            await PublishSnapshot(cancellationToken, emitBootInfo).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger?.LogError(ex, "Failed to publish AI provenance snapshot");
        }
    }

    private async Task PublishSnapshot(CancellationToken ct, bool emitBootInfo)
    {
        var registry = provenance ?? ProvenanceRegistry.Current;
        var module = registry.GetOrCreateModule(AiPillarManifest.PillarCode, "Koan.AI");

        await PublishAdapterRoster(module, ct).ConfigureAwait(false);
        PublishSourceHealth(module);
        PublishPlaybooks(module);
        PublishCapabilityElections(emitBootInfo);
    }

    private Task PublishAdapterRoster(ProvenanceModuleWriter module, CancellationToken ct)
    {
        var summaries = new List<string>();

        foreach (var adapter in adapters.All)
        {
            var summary = new StringBuilder();
            summary.Append(adapter.Id);
            summary.Append(" (type=").Append(adapter.Type).Append(')');

            // Structural capability detection via ISP interfaces
            summary.Append(" chat=").Append(adapter is Contracts.Adapters.IChatAdapter ? "yes" : "no");
            summary.Append(" embed=").Append(adapter is Contracts.Adapters.IEmbedAdapter ? "yes" : "no");
            summary.Append(" ocr=").Append(adapter is Contracts.Adapters.IOcrAdapter ? "yes" : "no");

            if (adapter.ModelManager is not null)
            {
                summary.Append(" provision=yes");
            }

            summaries.Add(summary.ToString());
        }

        module.SetSetting(KoanAiProvenanceItems.AdapterRoster.Key, setting => setting
            .Label(KoanAiProvenanceItems.AdapterRoster.Label)
            .Description(KoanAiProvenanceItems.AdapterRoster.Description)
            .Value(summaries.Count > 0 ? string.Join("; ", summaries) : "(none)")
            .Source(ProvenanceSettingSource.Custom)
            .Consumers(KoanAiProvenanceItems.AdapterRoster.DefaultConsumers?.ToArray() ?? [])
            .State(ProvenanceSettingState.Configured));

        return Task.CompletedTask;
    }

    private void PublishSourceHealth(ProvenanceModuleWriter module)
    {
        var allSources = sources.GetAllSources();
        if (allSources.Count == 0)
        {
            module.SetSetting(KoanAiProvenanceItems.SourceMemberStatus.Key, setting => setting
                .Label(KoanAiProvenanceItems.SourceMemberStatus.Label)
                .Description(KoanAiProvenanceItems.SourceMemberStatus.Description)
                .Value("(no sources registered)")
                .Source(ProvenanceSettingSource.Custom)
                .Consumers(KoanAiProvenanceItems.SourceMemberStatus.DefaultConsumers?.ToArray() ?? [])
                .State(ProvenanceSettingState.Default));
            return;
        }

        var details = new List<string>(allSources.Count);
        foreach (var source in allSources.OrderByDescending(s => s.Priority))
        {
            var memberSummaries = source.Members.Select(member =>
            {
                var health = member.HealthState.ToString();
                return $"{member.Name} [{health}]";
            });

            var healthState = source.GetHealthState();
            details.Add($"{source.Name} (enabled={source.IsEnabled.ToString().ToLowerInvariant()}, priority={source.Priority}, policy={source.Policy}, health={healthState}): {string.Join(", ", memberSummaries)}");
        }

        module.SetSetting(KoanAiProvenanceItems.SourceMemberStatus.Key, setting => setting
            .Label(KoanAiProvenanceItems.SourceMemberStatus.Label)
            .Description(KoanAiProvenanceItems.SourceMemberStatus.Description)
            .Value(string.Join("; ", details))
            .Source(ProvenanceSettingSource.Custom)
            .Consumers(KoanAiProvenanceItems.SourceMemberStatus.DefaultConsumers?.ToArray() ?? [])
            .State(ProvenanceSettingState.Configured));
    }

    private void PublishPlaybooks(ProvenanceModuleWriter module)
    {
        var playbooks = catalog?.Playbooks ?? [];
        if (playbooks.Length == 0)
        {
            module.SetSetting(KoanAiProvenanceItems.Playbooks.Key, setting => setting
                .Label(KoanAiProvenanceItems.Playbooks.Label)
                .Description(KoanAiProvenanceItems.Playbooks.Description)
                .Value("(none)")
                .Source(ProvenanceSettingSource.Auto)
                .Consumers(KoanAiProvenanceItems.Playbooks.DefaultConsumers?.ToArray() ?? [])
                .State(ProvenanceSettingState.Default));
            return;
        }

        var summaries = new List<string>(playbooks.Length);
        foreach (var p in playbooks.OrderBy(static p => p.PlaybookType.FullName, StringComparer.Ordinal))
        {
            var works = p.WorkTypes.Length == 0
                ? "none"
                : string.Join(", ", p.WorkTypes.Select(static t => t.Name));
            var understands = p.UnderstandTypes.Length == 0
                ? "none"
                : string.Join(", ", p.UnderstandTypes.Select(static t => t.Name));
            var summary = $"{p.PlaybookType.Name} ({p.InputType.Name} -> {p.OutputType.Name}; work=[{works}]; understand=[{understands}])";
            summaries.Add(summary);

            facts?.Record(new KoanFactDescriptor(
                Code: "koan.ai.playbook.compiled",
                Kind: KoanFactKind.Discovery,
                State: KoanFactState.Observed,
                Subject: $"ai:playbook:{p.PlaybookType.Name}",
                Summary: summary,
                ReasonCode: "build-time-topology",
                Correction: null,
                Source: "Sylin.Koan.AI",
                CorrelationId: $"ai:playbook:{p.PlaybookType.FullName}"));
        }

        module.SetSetting(KoanAiProvenanceItems.Playbooks.Key, setting => setting
            .Label(KoanAiProvenanceItems.Playbooks.Label)
            .Description(KoanAiProvenanceItems.Playbooks.Description)
            .Value(string.Join("; ", summaries))
            .Source(ProvenanceSettingSource.Custom)
            .Consumers(KoanAiProvenanceItems.Playbooks.DefaultConsumers?.ToArray() ?? [])
            .State(ProvenanceSettingState.Configured));
    }

    private void PublishCapabilityElections(bool emitBootInfo)
    {
        var allSources = sources.GetAllSources();
        var enabledSources = allSources.Where(static s => s.IsEnabled).ToArray();
        if (enabledSources.Length == 0)
        {
            return;
        }

        var chatWinner = ElectForCapability<IChatAdapter>(enabledSources, AiCapability.Chat);
        var embedWinner = ElectForCapability<IEmbedAdapter>(enabledSources, AiCapability.Embed, "Embedding");
        var judgeWinner = ElectJudge(enabledSources, chatWinner);

        RecordElectionFact("ai.elected.chat", "ai:chat", "Chat", chatWinner);
        RecordElectionFact("ai.elected.embed", "ai:embed", "Embed", embedWinner);
        RecordElectionFact("ai.elected.judge", "ai:judge", "Judge", judgeWinner);

        if (!emitBootInfo)
        {
            return;
        }

        var primary = chatWinner ?? embedWinner ?? judgeWinner;
        if (primary is null)
        {
            return;
        }

        var context = new List<(string Key, object? Value)>(6)
        {
            ("source", primary.Source.Name),
            ("provider", primary.Source.Provider),
            ("priority", primary.Source.Priority)
        };
        if (chatWinner is not null)
            context.Add(("chat", $"{chatWinner.Source.Name}/{chatWinner.Source.Provider}@{chatWinner.Source.Priority}"));
        if (embedWinner is not null)
            context.Add(("embed", $"{embedWinner.Source.Name}/{embedWinner.Source.Provider}@{embedWinner.Source.Priority}"));
        if (judgeWinner is not null)
            context.Add(("judge", $"{judgeWinner.Source.Name}/{judgeWinner.Source.Provider}@{judgeWinner.Source.Priority}"));

        KoanLog.BootInfo(
            logger,
            "ai.election",
            $"{primary.Source.Name} (provider={primary.Source.Provider}, priority={primary.Source.Priority})",
            context.ToArray());
    }

    private void RecordElectionFact(string code, string subject, string label, ElectedCapability? winner)
    {
        if (winner is null || facts is null)
        {
            return;
        }

        facts.Record(new KoanFactDescriptor(
            Code: code,
            Kind: KoanFactKind.Election,
            State: KoanFactState.Selected,
            Subject: subject,
            Summary: $"{label} elected source '{winner.Source.Name}' (provider={winner.Source.Provider}, priority={winner.Source.Priority}, capability={winner.Capability}).",
            ReasonCode: winner.ReasonCode,
            Correction: null,
            Source: "Sylin.Koan.AI",
            CorrelationId: code));
    }

    private ElectedCapability? ElectJudge(AiSourceDefinition[] enabledSources, ElectedCapability? chatWinner)
    {
        var evaluator = ElectForCapability<IEvaluatorAdapter>(enabledSources, AiCapability.Evaluate, "Judge");
        if (evaluator is not null)
        {
            return evaluator;
        }

        var reranker = ElectForCapability<IRerankAdapter>(enabledSources, AiCapability.Rerank);
        if (reranker is not null)
        {
            return reranker;
        }

        return chatWinner is null
            ? null
            : chatWinner with { ReasonCode = "chat-fallback" };
    }

    private ElectedCapability? ElectForCapability<TAdapter>(
        AiSourceDefinition[] enabledSources,
        string capability,
        params string[] aliases)
        where TAdapter : class, IAiAdapter
    {
        var explicitSelected = endpointCatalog?.GetSelectedSource(capability);
        if (string.IsNullOrWhiteSpace(explicitSelected))
        {
            foreach (var alias in aliases)
            {
                explicitSelected = endpointCatalog?.GetSelectedSource(alias);
                if (!string.IsNullOrWhiteSpace(explicitSelected))
                {
                    break;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(explicitSelected))
        {
            var source = FindEnabledByName(enabledSources, explicitSelected);
            if (source is not null && SupportsCapability<TAdapter>(source, capability, aliases))
            {
                return new ElectedCapability(source, capability, "selected-by-capability");
            }
        }

        var defaultSelected = endpointCatalog?.SelectedSourceId;
        if (!string.IsNullOrWhiteSpace(defaultSelected))
        {
            var source = FindEnabledByName(enabledSources, defaultSelected);
            if (source is not null && SupportsCapability<TAdapter>(source, capability, aliases))
            {
                return new ElectedCapability(source, capability, "selected-default");
            }
        }

        var candidates = enabledSources
            .Where(s => SupportsCapability<TAdapter>(s, capability, aliases))
            .OrderByDescending(static s => s.Priority)
            .ThenBy(static s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (candidates.Length == 0)
        {
            return null;
        }

        return new ElectedCapability(
            candidates[0],
            capability,
            candidates.Length > 1 ? "priority-election" : "single-candidate");
    }

    private static AiSourceDefinition? FindEnabledByName(AiSourceDefinition[] enabledSources, string sourceHint)
    {
        var sep = sourceHint.IndexOf("::", StringComparison.Ordinal);
        var name = (sep < 0 ? sourceHint : sourceHint[..sep]).Trim();
        return enabledSources.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private bool SupportsCapability<TAdapter>(AiSourceDefinition source, string capability, string[] aliases)
        where TAdapter : class, IAiAdapter
    {
        if (adapters.Get(source.Provider) is not TAdapter typed)
        {
            return false;
        }

        var adapterSupports = typed.Capabilities.Count == 0
            || typed.HasCapability(capability)
            || aliases.Any(typed.HasCapability);
        if (!adapterSupports)
        {
            return false;
        }

        var hasDeclaredCapabilities = source.Capabilities.Count > 0
            || source.Members.Any(static m => m.Capabilities is { Count: > 0 });
        if (!hasDeclaredCapabilities)
        {
            return true;
        }

        if (MatchesCapabilityMap(source.Capabilities, capability, aliases))
        {
            return true;
        }

        return source.Members.Any(member => MatchesCapabilityMap(source.GetEffectiveCapabilities(member), capability, aliases));
    }

    private static bool MatchesCapabilityMap(
        IReadOnlyDictionary<string, AiCapabilityConfig> map,
        string capability,
        string[] aliases)
    {
        if (map.ContainsKey(capability))
        {
            return true;
        }

        foreach (var alias in aliases)
        {
            if (map.ContainsKey(alias))
            {
                return true;
            }
        }

        return false;
    }

    private sealed record ElectedCapability(AiSourceDefinition Source, string Capability, string ReasonCode);
}
