using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Patch;

/// <summary>
/// Executes provider-neutral RFC 6902 <see cref="PatchPayload{TKey}"/> operations (<c>add</c>, <c>remove</c>,
/// <c>replace</c>, <c>move</c>, <c>copy</c>, <c>test</c>) over <see cref="JsonNode"/> / <see cref="JsonObject"/> /
/// <see cref="JsonArray"/> with typed admission and immutable identity/<c>__koan_type</c> protection.
/// </summary>
public static class PatchOpsExecutor
{
    public static void Apply<TEntity, TKey>(TEntity target, PatchPayload<TKey> payload)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(payload);

        var updated = ApplyToCopy(target, payload);
        CopySettableProperties(target, updated);
    }

    public static TEntity ApplyToCopy<TEntity, TKey>(TEntity target, PatchPayload<TKey> payload)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(payload);

        var runtimeType = target.GetType();
        var doc = EntityJsonSerialization.SerializeDocumentObject(target);
        var options = payload.Options ?? new PatchOptions();

        foreach (var op in payload.Ops)
        {
            switch (op.Op.ToLowerInvariant())
            {
                case "add":
                    ValidateWriteTarget(doc, runtimeType, op.Path);
                    AddAtPointer(doc, op.Path, op.Value?.DeepClone());
                    break;

                case "replace":
                    ValidateWriteTarget(doc, runtimeType, op.Path);
                    ReplaceAtPointer(doc, op.Path, op.Value?.DeepClone());
                    break;

                case "remove":
                    var targetType = ValidateWriteTarget(doc, runtimeType, op.Path);
                    RemoveAtPointer(doc, op.Path, targetType, options);
                    break;

                case "move":
                {
                    if (string.IsNullOrWhiteSpace(op.From))
                        throw new ArgumentException("RFC 6902 'move' requires a non-empty 'from' pointer.");
                    var fromType = ValidateWriteTarget(doc, runtimeType, op.From);
                    ValidateWriteTarget(doc, runtimeType, op.Path);
                    if (string.Equals(op.From, op.Path, StringComparison.Ordinal))
                        break;
                    var moved = GetAtPointer(doc, op.From)?.DeepClone();
                    RemoveAtPointer(doc, op.From, fromType, options);
                    AddAtPointer(doc, op.Path, moved);
                    break;
                }

                case "copy":
                {
                    if (string.IsNullOrWhiteSpace(op.From))
                        throw new ArgumentException("RFC 6902 'copy' requires a non-empty 'from' pointer.");
                    ValidateWriteTarget(doc, runtimeType, op.Path);
                    var copied = GetAtPointer(doc, op.From)?.DeepClone();
                    AddAtPointer(doc, op.Path, copied);
                    break;
                }

                case "test":
                {
                    var actual = GetAtPointer(doc, op.Path);
                    if (!JsonNode.DeepEquals(actual, op.Value))
                        throw new InvalidOperationException($"Patch test failed at '{op.Path}'.");
                    break;
                }

                default:
                    throw new InvalidOperationException($"Unknown patch op '{op.Op}'.");
            }
        }

        return (TEntity)EntityJsonSerialization.MaterializeDocument(doc, runtimeType);
    }

    private static Type? ValidateWriteTarget(JsonObject root, Type rootType, string pointer)
    {
        var segments = ParsePointer(pointer);
        JsonNode? currentNode = root;
        Type? currentType = rootType;

        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            var isLeaf = i == segments.Length - 1;

            if (currentType is null || EntityPatchDocument.IsRawData(currentType))
            {
                if (currentNode is JsonObject jo)
                {
                    var propName = FindExistingPropertyName(jo, seg) ?? seg;
                    jo.TryGetPropertyValue(propName, out currentNode);
                }
                else
                {
                    currentNode = null;
                }
                currentType = null;
                continue;
            }

            var typeInfo = EntityPatchDocument.AdmissionOptions.GetTypeInfo(currentType);

            if (typeInfo.Kind == JsonTypeInfoKind.Object)
            {
                var isEntity = EntityDescriptor.TryFor(currentType, out _);
                var property = EntityPatchDocument.Resolve(typeInfo, seg);
                var identity = isEntity
                    ? currentType.GetProperty("Id", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    : null;

                if (isEntity && (EntityPatchDocument.IsReservedName(seg) ||
                                 (property is not null && identity is not null &&
                                  string.Equals(EntityPatchDocument.ClrName(property), identity.Name, StringComparison.Ordinal))))
                {
                    throw new InvalidOperationException("Identity mutation is not allowed via patch.");
                }

                if (property is not null)
                {
                    if (!EntityPatchDocument.CallerWritable(property) && isLeaf)
                        throw new InvalidOperationException($"Property '{property.Name}' is not writable via patch.");

                    if (isLeaf) return property.PropertyType;

                    if (currentNode is JsonObject jo && jo.TryGetPropertyValue(property.Name, out var childNode))
                    {
                        currentNode = childNode;
                        currentType = childNode is JsonObject childObj
                            ? EntityPatchDocument.GoverningType(property.PropertyType, childObj)
                            : property.PropertyType;
                    }
                    else
                    {
                        currentNode = null;
                        currentType = property.PropertyType;
                    }
                    continue;
                }

                var hasExtensionData = typeInfo.Properties.Any(static p => p.IsExtensionData);
                if (hasExtensionData)
                {
                    if (isLeaf) return typeof(object);
                    if (currentNode is JsonObject jo && jo.TryGetPropertyValue(seg, out var extNode))
                        currentNode = extNode;
                    else
                        currentNode = null;
                    currentType = typeof(object);
                    continue;
                }

                return null;
            }

            if (typeInfo.Kind == JsonTypeInfoKind.Dictionary)
            {
                var valueType = typeInfo.ElementType ?? typeof(object);
                if (isLeaf) return valueType;

                if (currentNode is JsonObject jo && jo.TryGetPropertyValue(seg, out var entryNode))
                {
                    currentNode = entryNode;
                    currentType = entryNode is JsonObject entryObj
                        ? EntityPatchDocument.GoverningType(valueType, entryObj)
                        : valueType;
                }
                else
                {
                    currentNode = null;
                    currentType = valueType;
                }
                continue;
            }

            if (typeInfo.Kind == JsonTypeInfoKind.Enumerable)
            {
                var elemType = typeInfo.ElementType ?? typeof(object);
                if (isLeaf) return elemType;

                if (currentNode is JsonArray arr && TryParseIndex(seg, arr.Count, allowEnd: false, out var idx))
                    currentNode = arr[idx];
                else
                    currentNode = null;
                currentType = elemType;
                continue;
            }

            return null;
        }

        return currentType;
    }

    private static JsonNode? GetAtPointer(JsonObject root, string pointer)
    {
        var segments = ParsePointer(pointer);
        JsonNode? cur = root;

        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (cur is JsonObject obj)
            {
                var name = FindExistingPropertyName(obj, seg)
                    ?? throw new InvalidOperationException($"JSON Pointer segment '{seg}' not found at '{pointer}'.");
                cur = obj[name];
            }
            else if (cur is JsonArray arr)
            {
                if (!TryParseIndex(seg, arr.Count, allowEnd: false, out var idx))
                    throw new InvalidOperationException($"Invalid array index '{seg}' at '{pointer}'.");
                cur = arr[idx];
            }
            else
            {
                throw new JsonException($"Cannot traverse non-container node at segment '{seg}' in '{pointer}'.");
            }
        }

        return cur;
    }

    private static void AddAtPointer(JsonObject root, string pointer, JsonNode? value)
    {
        var (parent, leaf) = ResolveParentForWrite(root, pointer);
        if (parent is JsonObject obj)
        {
            obj[leaf] = value;
            return;
        }

        if (parent is JsonArray arr)
        {
            if (leaf == "-")
            {
                arr.Add(value);
                return;
            }

            if (!TryParseIndex(leaf, arr.Count, allowEnd: true, out var idx))
                throw new InvalidOperationException($"Invalid array index '{leaf}' in '{pointer}'.");
            arr.Insert(idx, value);
            return;
        }

        throw new JsonException($"Cannot apply 'add' to non-container node at '{pointer}'.");
    }

    private static void ReplaceAtPointer(JsonObject root, string pointer, JsonNode? value)
    {
        var (parent, leaf) = ResolveParentForWrite(root, pointer);
        if (parent is JsonObject obj)
        {
            obj[leaf] = value;
            return;
        }

        if (parent is JsonArray arr)
        {
            if (!TryParseIndex(leaf, arr.Count, allowEnd: false, out var idx))
                throw new InvalidOperationException($"Invalid array index '{leaf}' in '{pointer}'.");
            arr[idx] = value;
            return;
        }

        throw new JsonException($"Cannot apply 'replace' to non-container node at '{pointer}'.");
    }

    private static void RemoveAtPointer(JsonObject root, string pointer, Type? memberType, PatchOptions options)
    {
        var (parent, leaf) = ResolveParentForRead(root, pointer);
        if (parent is JsonObject obj)
        {
            if (memberType is not null && !EntityPatchDocument.IsRawData(memberType))
            {
                var nonNullable = memberType.IsValueType && Nullable.GetUnderlyingType(memberType) is null;
                if (nonNullable && options.MergeNulls == MergePatchNullPolicy.Reject)
                {
                    throw new InvalidOperationException(
                        $"Null/remove not allowed for non-nullable property '{leaf}' when MergeNulls is Reject.");
                }

                obj[leaf] = nonNullable ? EntityPatchDocument.ClrDefault(memberType) : null;
            }
            else
            {
                obj.Remove(leaf);
            }
            return;
        }

        if (parent is JsonArray arr)
        {
            if (!TryParseIndex(leaf, arr.Count, allowEnd: false, out var idx))
                throw new InvalidOperationException($"Invalid array index '{leaf}' in '{pointer}'.");
            arr.RemoveAt(idx);
            return;
        }

        throw new JsonException($"Cannot apply 'remove' to non-container node at '{pointer}'.");
    }

    private static (JsonNode parent, string leaf) ResolveParentForWrite(JsonObject root, string pointer)
    {
        var segments = ParsePointer(pointer);
        JsonNode cur = root;

        for (var i = 0; i < segments.Length - 1; i++)
        {
            var seg = segments[i];
            if (cur is JsonObject obj)
            {
                var propName = FindExistingPropertyName(obj, seg) ?? seg;
                if (!obj.TryGetPropertyValue(propName, out var next) || next is null)
                {
                    var created = new JsonObject();
                    obj[propName] = created;
                    cur = created;
                }
                else if (next is JsonObject or JsonArray)
                {
                    cur = next;
                }
                else
                {
                    throw new JsonException($"Cannot traverse scalar value at segment '{seg}' in pointer '{pointer}'.");
                }
            }
            else if (cur is JsonArray arr)
            {
                if (!TryParseIndex(seg, arr.Count, allowEnd: false, out var idx))
                    throw new InvalidOperationException($"Invalid array index '{seg}' in '{pointer}'.");
                cur = arr[idx] ?? throw new JsonException($"Null array element at segment '{seg}' in '{pointer}'.");
            }
            else
            {
                throw new JsonException($"Cannot traverse non-container node at segment '{seg}' in '{pointer}'.");
            }
        }

        var leafSeg = segments[^1];
        var leaf = cur is JsonObject parentObj
            ? FindExistingPropertyName(parentObj, leafSeg) ?? leafSeg
            : leafSeg;
        return (cur, leaf);
    }

    private static (JsonNode parent, string leaf) ResolveParentForRead(JsonObject root, string pointer)
    {
        var segments = ParsePointer(pointer);
        JsonNode cur = root;

        for (var i = 0; i < segments.Length - 1; i++)
        {
            var seg = segments[i];
            if (cur is JsonObject obj)
            {
                var propName = FindExistingPropertyName(obj, seg);
                if (propName is null || !obj.TryGetPropertyValue(propName, out var next) || next is null)
                    throw new InvalidOperationException($"JSON Pointer segment '{seg}' not found in '{pointer}'.");
                if (next is not (JsonObject or JsonArray))
                    throw new JsonException($"Cannot traverse scalar value at segment '{seg}' in '{pointer}'.");
                cur = next;
            }
            else if (cur is JsonArray arr)
            {
                if (!TryParseIndex(seg, arr.Count, allowEnd: false, out var idx))
                    throw new InvalidOperationException($"Invalid array index '{seg}' in '{pointer}'.");
                cur = arr[idx] ?? throw new JsonException($"Null array element at segment '{seg}' in '{pointer}'.");
            }
            else
            {
                throw new JsonException($"Cannot traverse non-container node at segment '{seg}' in '{pointer}'.");
            }
        }

        var leafSeg = segments[^1];
        var leaf = cur is JsonObject parentObj
            ? FindExistingPropertyName(parentObj, leafSeg) ?? leafSeg
            : leafSeg;
        return (cur, leaf);
    }

    private static string[] ParsePointer(string pointer)
    {
        if (string.IsNullOrWhiteSpace(pointer) || !pointer.StartsWith('/'))
            throw new ArgumentException("Invalid JSON Pointer.");
        var segments = pointer.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            throw new ArgumentException("Invalid JSON Pointer.");
        for (var i = 0; i < segments.Length; i++)
            segments[i] = Unescape(segments[i]);
        return segments;
    }

    private static string? FindExistingPropertyName(JsonObject obj, string name)
    {
        string? insensitive = null;
        foreach (var p in obj)
        {
            if (string.Equals(p.Key, name, StringComparison.Ordinal))
                return p.Key;
            if (insensitive is null && string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase))
                insensitive = p.Key;
        }
        return insensitive;
    }

    private static bool TryParseIndex(string segment, int count, bool allowEnd, out int index)
    {
        if (!int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out index))
            return false;
        return allowEnd ? index >= 0 && index <= count : index >= 0 && index < count;
    }

    private static string Unescape(string segment) => segment.Replace("~1", "/").Replace("~0", "~");

    private static void CopySettableProperties(object target, object updated)
    {
        var type = target.GetType();
        foreach (var prop in type.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
        {
            if (prop.GetIndexParameters().Length != 0) continue;
            var setter = prop.GetSetMethod(nonPublic: true);
            if (setter is null || !prop.CanRead) continue;
            var newValue = prop.GetValue(updated);
            setter.Invoke(target, [newValue]);
        }
    }
}
