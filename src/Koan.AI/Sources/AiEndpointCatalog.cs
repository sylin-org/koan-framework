using System.Collections.Concurrent;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;

namespace Koan.AI.Sources;

internal sealed class AiEndpointCatalog : IAiEndpointCatalog
{
    private readonly ConcurrentDictionary<string, AiEndpointDescriptor> _endpoints =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _selectedByCapability =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _selectionGate = new();
    private string? _selectedSourceId;

    public string? SelectedSourceId
    {
        get
        {
            lock (_selectionGate)
            {
                return _selectedSourceId;
            }
        }
    }

    public IReadOnlyDictionary<string, string> SelectedSourcesByCapability
        => _selectedByCapability.ToDictionary(
            static pair => pair.Key,
            static pair => pair.Value,
            StringComparer.OrdinalIgnoreCase);

    public void Register(AiEndpointDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrWhiteSpace(descriptor.Id);

        _endpoints[descriptor.Id.Trim()] = descriptor with { Id = descriptor.Id.Trim() };
    }

    public IReadOnlyCollection<AiEndpointDescriptor> GetAll()
        => _endpoints.Values
            .OrderByDescending(static e => e.BaselinePriority)
            .ThenBy(static e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public AiEndpointDescriptor? Get(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return _endpoints.GetValueOrDefault(id.Trim());
    }

    public bool TryGet(string id, out AiEndpointDescriptor? descriptor)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            descriptor = null;
            return false;
        }

        return _endpoints.TryGetValue(id.Trim(), out descriptor);
    }

    public string? GetSelectedSource(string? capability = null)
    {
        if (string.IsNullOrWhiteSpace(capability))
        {
            return SelectedSourceId;
        }

        var normalized = AiCapabilityAliases.Normalize(capability);
        if (_selectedByCapability.TryGetValue(normalized, out var selected))
        {
            return selected;
        }

        if (normalized.Equals("Embedding", StringComparison.OrdinalIgnoreCase) &&
            _selectedByCapability.TryGetValue(AiCapability.Embed, out selected))
        {
            return selected;
        }

        var trimmed = capability.Trim();
        if (!string.Equals(trimmed, normalized, StringComparison.OrdinalIgnoreCase) &&
            _selectedByCapability.TryGetValue(trimmed, out selected))
        {
            return selected;
        }

        return null;
    }

    public void SetSelectedSource(string? sourceId, string? capability = null)
    {
        if (string.IsNullOrWhiteSpace(capability))
        {
            lock (_selectionGate)
            {
                _selectedSourceId = string.IsNullOrWhiteSpace(sourceId) ? null : sourceId.Trim();
            }

            return;
        }

        var normalized = AiCapabilityAliases.Normalize(capability);
        if (string.IsNullOrWhiteSpace(sourceId))
        {
            _selectedByCapability.TryRemove(normalized, out _);
        }
        else
        {
            _selectedByCapability[normalized] = sourceId.Trim();
        }
    }

    public void ClearSelections()
    {
        lock (_selectionGate)
        {
            _selectedSourceId = null;
        }

        _selectedByCapability.Clear();
    }

    internal static string NormalizeCapabilityKey(string capability)
    {
        var trimmed = capability.Trim();
        if (trimmed.Equals("Embedding", StringComparison.OrdinalIgnoreCase))
        {
            return AiCapability.Embed;
        }

        return trimmed;
    }
}
