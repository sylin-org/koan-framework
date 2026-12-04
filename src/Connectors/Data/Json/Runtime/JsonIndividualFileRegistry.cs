using System.Collections.Concurrent;

namespace Koan.Data.Connector.Json.Runtime;

/// <summary>
/// Coordinates individual-file mutations with fixed host memory and protects storage-independent templates from
/// being claimed by incompatible Entity roots.
/// </summary>
internal sealed class JsonIndividualFileRegistry
{
    private readonly JsonFileRegistry _files;
    private readonly ConcurrentDictionary<string, AddressOwner> _addressOwners = new(JsonFileRegistry.PathComparer);

    internal JsonIndividualFileRegistry(JsonFileRegistry files) => _files = files;

    internal SemaphoreSlim Gate(string canonicalPath)
    {
        return _files.Gate(canonicalPath);
    }

    internal string ClaimAddress(string path, string container, Type rootType, Type keyType)
    {
        var address = JsonFileRegistry.CanonicalAddress(path);
        var requested = new AddressOwner(container, rootType, keyType);
        var owner = _addressOwners.GetOrAdd(address, requested);
        if (!JsonFileRegistry.PathComparer.Equals(owner.Container, container) || owner.RootType != rootType || owner.KeyType != keyType)
            throw new InvalidOperationException(
                $"JSON individual-file path '{path}' is addressed by incompatible containers or Entity roots ('{owner.Container}' and '{container}'). " +
                "The path omits '{storage}' and cannot isolate partition or container scope; include '{storage}' in IndividualFilePath.");
        return address;
    }

    internal void ReleaseAddress(string canonicalPath) => _addressOwners.TryRemove(canonicalPath, out _);

    private sealed record AddressOwner(string Container, Type RootType, Type KeyType);

}
