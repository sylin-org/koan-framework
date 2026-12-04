using Koan.AI.Contracts.Models;

namespace Koan.AI.Catalog;

/// <summary>
/// One read of a source's catalog (Ai§4, T3): the models it serves and whether the list is complete. Limit questions
/// are answered from it with no I/O.
/// </summary>
public sealed record AiModelSnapshot
{
    /// <summary>The models, each with its limits when the provider states them.</summary>
    public required IReadOnlyList<AiModelDescriptor> Models { get; init; }

    /// <summary>True when the list came from the provider's model route and is complete; false when it is the
    /// profile's default models.</summary>
    public required bool Authoritative { get; init; }

    /// <summary>Which read of the catalog this is; a refresh replaces only the read it was asked about.</summary>
    internal long Generation { get; init; }

    /// <summary>The entry for <paramref name="model"/>, or null when the snapshot does not list it.</summary>
    public AiModelDescriptor? Find(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return null;
        var name = model.Trim();
        AiModelDescriptor? alias = null;
        var ambiguous = false;
        foreach (var entry in Models)
        {
            if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)) return entry;
            if (!entry.Aliases.Any(value => string.Equals(value, name, StringComparison.OrdinalIgnoreCase))) continue;
            ambiguous |= alias is not null;
            alias = entry;
        }

        return ambiguous ? null : alias;
    }
}
