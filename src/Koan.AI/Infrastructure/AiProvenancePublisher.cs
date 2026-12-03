using Koan.AI.Limits;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Initialization;
using Koan.AI.Pillars;
using Koan.AI.Routing;
using Koan.Core.Nodes;
using Koan.Core.Diagnostics;
using Koan.Core.Logging;
using Koan.Core.Provenance;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Infrastructure;

/// <summary>
/// Projects the sources compiled by <c>AiModule.Start</c> into live provenance: each composed source's slot, its node's
/// state and the verbs the election record names it for. Election facts are the compose step's
/// (<c>AiSourceComposition</c>), which elects once.
/// </summary>
internal sealed class AiProvenancePublisher(
    AdapterGraph graph,
    AiElection election,
    IProvenanceRegistry? provenance = null,
    ILogger<AiProvenancePublisher>? logger = null,
    AiCompositionCatalog? catalog = null,
    IKoanRuntimeFactRecorder? facts = null)
{
    public Task Publish(CancellationToken cancellationToken)
        => PublishCore(cancellationToken);

    internal Task PublishStartup(CancellationToken cancellationToken)
        => PublishCore(cancellationToken);

    private async Task PublishCore(CancellationToken cancellationToken)
    {
        try
        {
            await PublishSnapshot(cancellationToken).ConfigureAwait(false);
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

    private async Task PublishSnapshot(CancellationToken ct)
    {
        var registry = provenance ?? ProvenanceRegistry.Current;
        var module = registry.GetOrCreateModule(AiPillarManifest.PillarCode, "Koan.AI");

        await PublishAdapterRoster(module, ct).ConfigureAwait(false);
        PublishSourceHealth(module);
        PublishPlaybooks(module);
    }

    private Task PublishAdapterRoster(ProvenanceModuleWriter module, CancellationToken ct)
    {
        var summaries = new List<string>();

        foreach (var slot in AiSourceSlot.All(graph))
        {
            var adapter = slot.Provider;
            var summary = new StringBuilder();
            summary.Append(adapter.Id);
            summary.Append(" (type=").Append(adapter.Type).Append(')');
            summary.Append(" state=").Append(slot.Node.Status.State);

            // Structural capability detection via ISP interfaces
            summary.Append(" chat=").Append(adapter is Contracts.Adapters.IChat ? "yes" : "no");
            summary.Append(" embed=").Append(adapter is Contracts.Adapters.IEmbed ? "yes" : "no");
            summary.Append(" ocr=").Append(adapter is Contracts.Adapters.IOcr ? "yes" : "no");

            if (adapter.ModelManager is not null)
            {
                summary.Append(" provision=yes");
            }

            var elected = election.VerbsOf(adapter.Id);
            if (elected.Count > 0)
            {
                summary.Append(" elected=").Append(string.Join(",", elected.OrderBy(static verb => verb)));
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

    // Each composed source as its node shows it now: state, reason and the route a call goes to.
    private void PublishSourceHealth(ProvenanceModuleWriter module)
    {
        var slots = AiSourceSlot.All(graph);
        var details = slots
            .OrderByDescending(static slot => slot.Profile.Priority)
            .ThenBy(static slot => slot.Provider.Id, StringComparer.Ordinal)
            .Select(static slot =>
            {
                var status = slot.Node.Status;
                return $"{slot.Provider.Id} (state={status.State}" +
                       (status.Reason is { } reason ? $", reason={reason}" : "") +
                       $", priority={slot.Profile.Priority}, route={slot.Serving().Route ?? "(none)"})";
            })
            .ToArray();

        module.SetSetting(KoanAiProvenanceItems.SourceStatus.Key, setting => setting
            .Label(KoanAiProvenanceItems.SourceStatus.Label)
            .Description(KoanAiProvenanceItems.SourceStatus.Description)
            .Value(details.Length > 0 ? string.Join("; ", details) : "(no sources composed)")
            .Source(ProvenanceSettingSource.Custom)
            .Consumers(KoanAiProvenanceItems.SourceStatus.DefaultConsumers?.ToArray() ?? [])
            .State(details.Length > 0 ? ProvenanceSettingState.Configured : ProvenanceSettingState.Default));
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
}
