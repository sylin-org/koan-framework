using Koan.AI.Limits;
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
/// Projects the adapter and source decisions compiled by <c>AiModule.Start</c> into live provenance. Election facts are
/// the compose step's (<c>AiSourceComposition</c>), which elects once.
/// </summary>
internal sealed class AiProvenancePublisher(
    IAiAdapterRegistry adapters,
    IAiSourceRegistry sources,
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

        foreach (var adapter in adapters.All)
        {
            var summary = new StringBuilder();
            summary.Append(adapter.Id);
            summary.Append(" (type=").Append(adapter.Type).Append(')');

            // Structural capability detection via ISP interfaces
            summary.Append(" chat=").Append(adapter is Contracts.Adapters.IChat ? "yes" : "no");
            summary.Append(" embed=").Append(adapter is Contracts.Adapters.IEmbed ? "yes" : "no");
            summary.Append(" ocr=").Append(adapter is Contracts.Adapters.IOcr ? "yes" : "no");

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
}
