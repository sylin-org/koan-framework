using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;
using Koan.AI.Initialization;
using Koan.AI.Limits;
using Koan.AI.Resolution;
using Koan.AI.Routing;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;

namespace Koan.AI.Sources;

/// <summary>
/// Runtime source discovery and live selection exposed via <see cref="Ai.Sources"/>. The sources are the host's
/// composed slots; a selection replaces verbs' election records and never changes a node.
/// </summary>
public sealed class AiSourceSelector
{
    private const string Operation = "AI source selection";

    internal AiSourceSelector()
    {
    }

    /// <summary>Every source the host composed, each with its node's status as it stands now.</summary>
    public IReadOnlyList<AiEndpointDescriptor> All()
        => AppHost.Current?.GetService(typeof(AdapterGraph)) is AdapterGraph graph
            ? AiSourceSlot.All(graph).Select(Describe).ToArray()
            : [];

    /// <summary>
    /// Selects <paramref name="sourceId"/> for <paramref name="capability"/>'s verb, or, with none, for every verb the
    /// source carries. A source the host did not compose, whose node does not serve, or whose adapter does not carry
    /// the verb is refused.
    /// </summary>
    public void Select(string sourceId, string? capability = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceId);

        var graph = AppHost.GetRequiredService<AdapterGraph>(Operation);
        var election = AppHost.GetRequiredService<AiElection>(Operation);
        var id = sourceId.Trim();
        var slot = AiSourceSlot.Of(graph, id)
            ?? throw new InvalidOperationException($"AI source '{id}' is not registered.");

        var status = slot.Node.Status;
        if (!status.Serves)
        {
            throw new InvalidOperationException(
                $"AI source '{slot.Provider.Id}' is {status.State}{(status.Reason is { } reason ? $" ({reason})" : "")} " +
                $"and cannot be selected: {status.Message}" +
                (status.Correction is { } correction ? $" {correction}" : string.Empty));
        }

        var why = $"selected at runtime through Ai.Sources.Select('{slot.Provider.Id}')";
        if (!string.IsNullOrWhiteSpace(capability))
        {
            var verb = ProtocolAdapterResolver.Verb(capability);
            if (!AiSourceComposition.InterfaceOf(verb).IsInstanceOfType(slot.Provider))
            {
                var usable = ProtocolAdapterResolver.Offering(graph, verb);
                throw new InvalidOperationException(
                    $"AI source '{slot.Provider.Id}' does not support capability '{verb}'. " +
                    $"Usable sources for '{verb}': {(usable.Count == 0 ? "(none)" : string.Join(", ", usable))}.");
            }

            election.Replace(new AiElected(verb, slot.Provider.Id, "selected", why, null));
            return;
        }

        foreach (var (verb, contract) in AiSourceComposition.Verbs)
        {
            if (contract.IsInstanceOfType(slot.Provider))
                election.Replace(new AiElected(verb, slot.Provider.Id, "selected", why, null));
        }
    }

    /// <summary>Returns every verb to the source compose elected.</summary>
    public void Reset()
    {
        if (AppHost.Current?.GetService(typeof(AiElection)) is AiElection election) election.Reset();
    }

    /// <summary>
    /// The source that serves <paramref name="capability"/>'s verb now; with none, the source chosen by name
    /// (configured or selected) that serves every verb it carries, else null.
    /// </summary>
    public string? Active(string? capability = null)
    {
        if (AppHost.Current?.GetService(typeof(AiElection)) is not AiElection election) return null;
        if (!string.IsNullOrWhiteSpace(capability))
            return ProtocolAdapterResolver.VerbOf(capability) is { } verb ? election.For(verb).Source : null;

        if (AppHost.Current?.GetService(typeof(AdapterGraph)) is not AdapterGraph graph) return null;
        var chosen = AiSourceSlot.All(graph)
            .Select(slot => (Id: slot.Provider.Id, Verbs: AiSourceComposition.Verbs
                .Where(each => each.Interface.IsInstanceOfType(slot.Provider))
                .Select(static each => each.Verb)
                .ToArray()))
            .Where(source => source.Verbs.Length > 0 && source.Verbs.All(verb =>
                election.For(verb) is { Reason: "configured" or "selected" } elected &&
                string.Equals(elected.Source, source.Id, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(static source => source.Verbs.Length)
            .ToArray();
        return chosen.Length == 1 || (chosen.Length > 1 && chosen[0].Verbs.Length > chosen[1].Verbs.Length)
            ? chosen[0].Id
            : null;
    }

    /// <summary>The read-time projection of one source: its slot and its node's status now.</summary>
    internal static AiEndpointDescriptor Describe(AiSourceSlot slot)
        => new(
            Id: slot.Provider.Id,
            Name: slot.Provider.Name,
            ProviderFamily: slot.Provider.Type,
            Transport: AiSourceComposition.Scheme(slot.Profile.Transport),
            Status: slot.Node.Status,
            Version: null,
            Capabilities: AiCapabilities.Of(slot.Provider).OrderBy(static name => name, StringComparer.OrdinalIgnoreCase).ToArray(),
            BaselinePriority: slot.Profile.Priority,
            Routes: slot.Node.Declaration.Routes is { Count: > 1 } routes
                ? routes.Select(route => (route, (NodeStatus?)slot.Node.RouteChild(route).Status)).ToArray()
                : slot.Node.Route is { } one ? [(one, null)] : []);
}
