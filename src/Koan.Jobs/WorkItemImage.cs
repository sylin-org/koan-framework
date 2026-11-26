using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Core.Polymorphism;

namespace Koan.Jobs;

/// <summary>
/// A work item as Koan Data persists it: its stored document, member by member (JOBS-0010). The document comes from the
/// same serializer and contract persistence writes with, so it holds exactly the members Koan stores — state behind a
/// non-public setter included, members the contract ignores excluded. The orchestrator takes one when it loads the item
/// for a job; at settle it compares the handler's copy against it to learn which members the handler changed, and the
/// stored row against it to learn which of those another writer changed meanwhile.
/// </summary>
internal sealed class WorkItemImage
{
    private readonly JsonObject _document;
    private readonly string _identity;

    private WorkItemImage(JsonObject document, string identity)
    {
        _document = document;
        _identity = identity;
    }

    /// <summary>The item's stored document, or null when the item cannot be serialized as Koan would store it.</summary>
    public static WorkItemImage? Capture(object item)
    {
        JsonObject document;
        try
        {
            document = EntityJsonSerialization.SerializeDocumentNode(item) as JsonObject
                ?? throw new JsonException($"'{item.GetType().FullName}' does not serialize to a JSON object.");
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidDataException)
        {
            return null;
        }

        return new WorkItemImage(document, IdentityMember(document));
    }

    /// <summary>The members of <paramref name="after"/> whose stored form differs from this image's.</summary>
    public List<string> ChangedIn(WorkItemImage after)
        => Members().Union(after.Members(), StringComparer.Ordinal)
            .Where(member => !Same(after, member))
            .ToList();

    /// <summary>The stored form of <paramref name="member"/>; null when the document does not hold it.</summary>
    public JsonNode? this[string member] => _document.TryGetPropertyValue(member, out var value) ? value : null;

    /// <summary>True when <paramref name="member"/> has the same stored form in both images.</summary>
    public bool Same(WorkItemImage other, string member)
    {
        var leftFound = _document.TryGetPropertyValue(member, out var left);
        var rightFound = other._document.TryGetPropertyValue(member, out var right);
        return Exact(leftFound, left, rightFound, right);
    }

    /// <summary>The same stored form, written out: a time at another offset of the same instant, or another kind of the
    /// same ticks, is another stored value.</summary>
    private static bool Exact(bool leftFound, JsonNode? left, bool rightFound, JsonNode? right)
    {
        if (leftFound != rightFound) return false;
        if (!leftFound) return true;
        if (left is null || right is null) return left is null && right is null;
        return left.GetValueKind() == right.GetValueKind()
               && string.Equals(left.ToJsonString(), right.ToJsonString(), StringComparison.Ordinal);
    }

    /// <summary>This document with <paramref name="members"/> taken from <paramref name="source"/>, materialized as
    /// <paramref name="type"/> through the serializer persistence restores with.</summary>
    public object With(WorkItemImage source, IEnumerable<string> members, Type type)
    {
        var merged = (JsonObject)_document.DeepClone();
        foreach (var member in members)
        {
            if (source._document.TryGetPropertyValue(member, out var value)) merged[member] = value?.DeepClone();
            else merged.Remove(member);
        }
        return EntityJsonSerialization.DeserializeDocument(merged.ToJsonString(), type);
    }

    /// <summary>The members that make up the item's state: every stored member but its identity and the Entity-family
    /// type hint, which no handler changes.</summary>
    private IEnumerable<string> Members()
        => _document
            .Select(property => property.Key)
            .Where(name => !string.Equals(name, _identity, StringComparison.Ordinal)
                           && !string.Equals(name, EntityFamilyStorage.TypeField, StringComparison.Ordinal));

    /// <summary>The document member that holds the identity: the Entity's <c>Id</c> under the document's naming.</summary>
    private static string IdentityMember(JsonObject document)
        => document.Select(p => p.Key)
               .FirstOrDefault(name => string.Equals(name, nameof(IEntity<string>.Id), StringComparison.OrdinalIgnoreCase))
           ?? "id";
}
